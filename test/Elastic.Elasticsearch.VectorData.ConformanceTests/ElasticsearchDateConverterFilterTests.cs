// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Serialization;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Serialization;
using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;
using Elastic.Transport;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// Filters on dates with converters of the source serializer. A converter of the dates writes the value of the filter as it
// writes the document, and the filter compares to the precision of its text; a converter of strings does not change the value
// of a date filter.
public class ElasticsearchDateConverterFilterTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly DateTime WholeSecond = new(2024, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    private static readonly (string Key, TimeSpan Offset)[] Offsets =
    [
        ("000", TimeSpan.Zero), ("120", TimeSpan.FromMilliseconds(120)), ("123", TimeSpan.FromMilliseconds(123)),
        ("125", TimeSpan.FromMilliseconds(125)), ("129", TimeSpan.FromMilliseconds(129)), ("130", TimeSpan.FromMilliseconds(130)), ("999", TimeSpan.FromMilliseconds(999)), ("next", TimeSpan.FromSeconds(1)),
        ("minute", TimeSpan.FromMinutes(1)),
    ];

    private static readonly ExpressionType[] Operators =
    [
        ExpressionType.Equal, ExpressionType.NotEqual, ExpressionType.GreaterThan, ExpressionType.GreaterThanOrEqual,
        ExpressionType.LessThan, ExpressionType.LessThanOrEqual,
    ];

    // none: no converter. date: the dates a year later, without milliseconds for a whole second, as System.Text.Json writes them.
    // epoch: the dates as milliseconds since the epoch, a number. string: a prefix before every string. both: date and string.
    // seconds and minutes: a fixed format without milliseconds, or without seconds. hundredths: a fixed format with hundredths of
    // a second, where the next millisecond changes the text after .129 but not after .123. nullable: the seconds format for DateTime? and
    // DateTimeOffset? only.
    public static TheoryData<string, bool> Cases => new()
    {
        { "seconds", false }, { "seconds", true },
        { "hundredths", false }, { "hundredths", true },
        { "minutes", false }, { "minutes", true },
        { "nullable", false }, { "nullable", true },
        { "none", false }, { "none", true },
        { "date", false }, { "date", true },
        { "epoch", false }, { "epoch", true },
        { "string", false }, { "string", true },
        { "both", false }, { "both", true },
    };

    // Each operator on DateTime and DateTimeOffset, with a bound on a whole second and one with milliseconds: the keys found
    // against the keys C# finds.
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_date_filter_finds_the_records_CSharp_finds(string converters, bool semanticKernelConnectorCompatibility)
    {
        var settings = new ElasticsearchClientSettings(
            new SingleNodePool(ElasticsearchTestStore.Instance.Client.ElasticsearchClientSettings.NodePool.Nodes.First().Uri),
            (_, clientSettings) => new DefaultSourceSerializer(clientSettings, options =>
            {
                if (converters is "date" or "both")
                {
                    options.Converters.Insert(0, new DateTimeAYearLater());
                    options.Converters.Insert(0, new DateTimeOffsetAYearLater());
                }

                if (converters is "epoch")
                {
                    options.Converters.Insert(0, new DateTimeEpochMilliseconds());
                    options.Converters.Insert(0, new DateTimeOffsetEpochMilliseconds());
                }

                if (converters is "seconds")
                {
                    options.Converters.Insert(0, new DateTimeFormat<DateTime>("yyyy-MM-dd'T'HH:mm:ssK"));
                    options.Converters.Insert(0, new DateTimeFormat<DateTimeOffset>("yyyy-MM-dd'T'HH:mm:sszzz"));
                }

                if (converters is "hundredths")
                {
                    options.Converters.Insert(0, new DateTimeFormat<DateTime>("yyyy-MM-dd'T'HH:mm:ss.ffK"));
                    options.Converters.Insert(0, new DateTimeFormat<DateTimeOffset>("yyyy-MM-dd'T'HH:mm:ss.ffzzz"));
                }

                if (converters is "minutes")
                {
                    options.Converters.Insert(0, new DateTimeFormat<DateTime>("yyyy-MM-dd'T'HH:mmK"));
                    options.Converters.Insert(0, new DateTimeFormat<DateTimeOffset>("yyyy-MM-dd'T'HH:mmzzz"));
                }

                if (converters is "nullable")
                {
                    options.Converters.Insert(0, new DateTimeFormat<DateTime?>("yyyy-MM-dd'T'HH:mm:ssK"));
                    options.Converters.Insert(0, new DateTimeFormat<DateTimeOffset?>("yyyy-MM-dd'T'HH:mm:sszzz"));
                }

                if (converters is "string" or "both")
                {
                    options.Converters.Insert(0, new PrefixedString());
                }
            }));
        using var store = new ElasticsearchVectorStore(new ElasticsearchClient(settings), ownsClient: true,
            new ElasticsearchVectorStoreOptions { SemanticKernelConnectorCompatibility = semanticKernelConnectorCompatibility });
        var collection = store.GetCollection<string, Record>(
            fixture.TestStore.AdjustCollectionName($"dateconverters_{converters}_{(semanticKernelConnectorCompatibility ? "sk" : "new")}"));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        var records = Offsets.Select(offset => new Record
        {
            Key = offset.Key,
            Dt = WholeSecond + offset.Offset,
            Dto = new DateTimeOffset(WholeSecond + offset.Offset),
            NullableDt = WholeSecond + offset.Offset,
            NullableDto = new DateTimeOffset(WholeSecond + offset.Offset),
            Vector = new float[] { 1, 0, 0, 0 },
        }).ToList();
        await collection.UpsertAsync(records, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

        var differences = new List<string>();
        foreach (var (property, op, bound) in Comparisons())
        {
            // C# compares the values and the bound to the unit the converter keeps.
            var unit = UnitOf(converters, property);
            var name = $"{property} {op} {bound:HH:mm:ss.fff}";
            var filter = Filter(property, op, bound);
            var expected = string.Join(",", records.Where(r => Filter(property, op, Truncate(bound, unit)).Compile()(Truncated(r, unit)))
                .Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal));
            string actual;
            try
            {
                actual = string.Join(",", (await collection.GetAsync(filter, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation))
                    .Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal));
            }
            catch (VectorStoreException exception)
            {
                actual = exception.GetType().Name;
            }

            if (actual != expected)
            {
                differences.Add($"{name}: [{actual}] instead of [{expected}]");
            }
        }

        Assert.Empty(differences);
    }

    public static TheoryData<string, bool> LimitCases => new()
    {
        { "none", false }, { "none", true },
        { "seconds", false }, { "seconds", true },
    };

    // The least and the greatest dates, as values and as bounds: the next millisecond of the greatest does not exist.
    [Theory]
    [MemberData(nameof(LimitCases))]
    public async Task The_least_and_the_greatest_dates_compare(string converters, bool semanticKernelConnectorCompatibility)
    {
        var settings = new ElasticsearchClientSettings(
            new SingleNodePool(ElasticsearchTestStore.Instance.Client.ElasticsearchClientSettings.NodePool.Nodes.First().Uri),
            (_, clientSettings) => new DefaultSourceSerializer(clientSettings, options =>
            {
                if (converters is "seconds")
                {
                    options.Converters.Insert(0, new DateTimeFormat<DateTime>("yyyy-MM-dd'T'HH:mm:ssK"));
                    options.Converters.Insert(0, new DateTimeFormat<DateTimeOffset>("yyyy-MM-dd'T'HH:mm:sszzz"));
                }
            }));
        using var store = new ElasticsearchVectorStore(new ElasticsearchClient(settings), ownsClient: true,
            new ElasticsearchVectorStoreOptions { SemanticKernelConnectorCompatibility = semanticKernelConnectorCompatibility });
        var collection = store.GetCollection<string, Record>(
            fixture.TestStore.AdjustCollectionName($"datelimits_{converters}_{(semanticKernelConnectorCompatibility ? "sk" : "new")}"));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        var least = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var greatest = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
        var records = new[] { ("least", least), ("middle", WholeSecond), ("greatest", greatest) }.Select(r => new Record
        {
            Key = r.Item1,
            Dt = r.Item2,
            Dto = new DateTimeOffset(r.Item2),
            NullableDt = r.Item2,
            NullableDto = new DateTimeOffset(r.Item2),
            Vector = new float[] { 1, 0, 0, 0 },
        }).ToList();
        await collection.UpsertAsync(records, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

        var unit = converters == "seconds" ? TimeSpan.FromSeconds(1) : TimeSpan.FromMilliseconds(1);
        var differences = new List<string>();
        foreach (var bound in new[] { least, greatest })
        {
            foreach (var op in Operators)
            {
                foreach (var property in new[] { nameof(Record.Dt), nameof(Record.Dto) })
                {
                    var name = $"{property} {op} {bound:yyyy-MM-dd}";
                    var expected = string.Join(",", records.Where(r => Filter(property, op, Truncate(bound, unit)).Compile()(Truncated(r, unit)))
                        .Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal));
                    string actual;
                    try
                    {
                        actual = string.Join(",", (await collection.GetAsync(Filter(property, op, bound), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation))
                            .Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal));
                    }
                    catch (Exception exception) when (exception is VectorStoreException or ArgumentOutOfRangeException)
                    {
                        actual = exception.GetType().Name;
                    }

                    if (actual != expected)
                    {
                        differences.Add($"{name}: [{actual}] instead of [{expected}]");
                    }
                }
            }
        }

        Assert.Empty(differences);
    }

    private static IEnumerable<(string Property, ExpressionType Op, DateTime Bound)> Comparisons()
        => from bound in new[] { WholeSecond, WholeSecond.AddMilliseconds(123), WholeSecond.AddMilliseconds(129) }
           from op in Operators
           from property in new[] { nameof(Record.Dt), nameof(Record.Dto), nameof(Record.NullableDt), nameof(Record.NullableDto) }
           select (property, op, bound);

    // r => r.Property op bound, with the bound of the type of the property.
    private static Expression<Func<Record, bool>> Filter(string property, ExpressionType op, DateTime bound)
    {
        var record = Expression.Parameter(typeof(Record), "r");
        var member = Expression.Property(record, property);
        var value = member.Type == typeof(DateTime) || member.Type == typeof(DateTime?) ? (object)bound : new DateTimeOffset(bound);
        return Expression.Lambda<Func<Record, bool>>(Expression.MakeBinary(op, member, Expression.Constant(value, member.Type)), record);
    }

    private static TimeSpan UnitOf(string converters, string property) => converters switch
    {
        "seconds" => TimeSpan.FromSeconds(1),
        "hundredths" => TimeSpan.FromMilliseconds(10),
        "minutes" => TimeSpan.FromMinutes(1),
        "nullable" when property.StartsWith("Nullable", StringComparison.Ordinal) => TimeSpan.FromSeconds(1),
        _ => TimeSpan.FromMilliseconds(1),
    };

    private static DateTime Truncate(DateTime value, TimeSpan unit)
        => new(value.Ticks - (value.Ticks % unit.Ticks), value.Kind);

    private static Record Truncated(Record record, TimeSpan unit) => new()
    {
        Key = record.Key,
        Dt = Truncate(record.Dt, unit),
        Dto = new DateTimeOffset(Truncate(record.Dto.UtcDateTime, unit)),
        NullableDt = Truncate(record.NullableDt!.Value, unit),
        NullableDto = new DateTimeOffset(Truncate(record.NullableDto!.Value.UtcDateTime, unit)),
    };

    // Writes a date with a fixed format, which can leave out milliseconds or seconds.
    internal sealed class DateTimeFormat<T>(string format) : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var text = reader.GetString() ?? "";
            var underlying = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            var value = underlying == typeof(DateTime)
                ? (object)DateTime.ParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal)
                : DateTimeOffset.ParseExact(text, format, CultureInfo.InvariantCulture);
            return (T)value;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => writer.WriteStringValue(value switch
            {
                DateTime dateTime => dateTime.ToString(format, CultureInfo.InvariantCulture),
                DateTimeOffset dateTimeOffset => dateTimeOffset.ToString(format, CultureInfo.InvariantCulture),
                _ => throw new JsonException("Not a date."),
            });
    }

    internal sealed class DateTimeAYearLater : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetDateTime().AddYears(-1);

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.AddYears(1));
    }

    internal sealed class DateTimeOffsetAYearLater : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetDateTimeOffset().AddYears(-1);

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.AddYears(1));
    }

    internal sealed class DateTimeEpochMilliseconds : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64()).UtcDateTime;

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
            => writer.WriteNumberValue(new DateTimeOffset(value).ToUnixTimeMilliseconds());
    }

    internal sealed class DateTimeOffsetEpochMilliseconds : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64());

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
            => writer.WriteNumberValue(value.ToUnixTimeMilliseconds());
    }

    internal sealed class PrefixedString : JsonConverter<string>
    {
        // The key of a record comes from the _id, which the converter did not write.
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
#if NET
            => reader.GetString() is { } text && text.StartsWith("S:", StringComparison.Ordinal) ? text[2..] : reader.GetString();
#else
            => reader.GetString() is { } text && text.StartsWith("S:", StringComparison.Ordinal) ? text.Substring(2) : reader.GetString();
#endif

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
            => writer.WriteStringValue("S:" + value);
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public DateTime Dt { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public DateTimeOffset Dto { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public DateTime? NullableDt { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public DateTimeOffset? NullableDto { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
