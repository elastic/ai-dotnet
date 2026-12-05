// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

#if NET
using System.Globalization;
#endif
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

// A [JsonConverter] on a property writes a text that the filter does not know: the filter would send the value, and find the
// wrong records. A converter of the source serializer writes the value of the filter too, so the filter finds the right ones.
public class ElasticsearchJsonConverterFilterTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly Guid First = new("6f9619ff-8b86-d011-b42d-00c04fc964ff");

    public static TheoryData<string> Filters => [.. FilterExpressions.Keys];

    private static readonly Dictionary<string, Expression<Func<Record, bool>>> FilterExpressions = new()
    {
        ["Id == guid"] = r => r.Id == First,
        ["Id != guid"] = r => r.Id != First,
        ["Contains Id"] = r => new[] { First }.Contains(r.Id),
        ["Upper == text"] = r => r.Upper == "foo",
        ["Flag"] = r => r.Flag,
        ["Named == null, converter handles null"] = r => r.Named == null,
        ["Named != null, converter handles null"] = r => r.Named != null,
        ["!Flag"] = r => !r.Flag,
        ["Tags Contains text"] = r => r.Tags.Contains("foo"),
        ["Tags Any text"] = r => r.Tags.Any(t => new[] { "foo" }.Contains(t)),
#if NET
        ["Day == January 1"] = r => r.Day == new DateOnly(2024, 1, 1),
        ["Day > June 1"] = r => r.Day > new DateOnly(2024, 6, 1),
#endif
    };

    [Theory]
    [MemberData(nameof(Filters))]
    public async Task A_filter_on_a_property_with_a_JsonConverter_throws(string filter)
    {
        var collection = await CreateCollectionAsync(fixture.TestStore.DefaultVectorStore, "converterfilters");

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            async () => await collection.GetAsync(FilterExpressions[filter], top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation));

        Assert.Contains("[JsonConverter]", exception.Message, StringComparison.Ordinal);
    }

    // A comparison with null compares the presence of the field, which the text of the converter does not change, unless the
    // converter handles null: then it throws, with the other filters on the property.
    [Fact]
    public async Task A_comparison_with_null_on_a_property_with_a_JsonConverter_works()
    {
        var collection = await CreateCollectionAsync(fixture.TestStore.DefaultVectorStore, "converterfilters_null");

        var isNull = await collection.GetAsync(r => r.Upper == null, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var isNotNull = await collection.GetAsync(r => r.Upper != null, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["none"], isNull.Select(r => r.Key));
        Assert.Equal(["empty", "first"], isNotNull.Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal));
    }

    // SemanticKernelConnectorCompatibility sends the value, as 0.3.1 did: the converter stored the Guid without hyphens, so the
    // filter finds no record.
    [Fact]
    public async Task With_SemanticKernelConnectorCompatibility_a_filter_sends_the_value()
    {
        var store = ElasticsearchTestStore.Instance.GetVectorStore(new() { SemanticKernelConnectorCompatibility = true });
        var collection = await CreateCollectionAsync(store, "converterfilters_sk");

        var keys = await collection.GetAsync(r => r.Id == First, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Empty(keys);
    }

    [Fact]
    public async Task A_converter_of_the_source_serializer_writes_the_value_of_the_filter()
    {
        var settings = new ElasticsearchClientSettings(
            new SingleNodePool(ElasticsearchTestStore.Instance.Client.ElasticsearchClientSettings.NodePool.Nodes.First().Uri),
            (_, clientSettings) => new DefaultSourceSerializer(clientSettings, options =>
            {
                options.Converters.Add(new GuidWithoutHyphens());
#if NET
                options.Converters.Add(new DateWithoutDashes());
#endif
            }));
        using var store = new ElasticsearchVectorStore(new ElasticsearchClient(settings), ownsClient: true);
        var collection = store.GetCollection<string, PlainRecord>(fixture.TestStore.AdjustCollectionName("converterfilters_serializer"));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(
        [
            new PlainRecord { Key = "first", Id = First, Vector = new float[] { 1, 0, 0, 0 } },
            new PlainRecord { Key = "empty", Id = Guid.Empty, Vector = new float[] { 0, 1, 0, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

        var equal = await collection.GetAsync(r => r.Id == First, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var contains = await collection.GetAsync(r => new[] { First }.Contains(r.Id), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["first"], equal.Select(r => r.Key));
        Assert.Equal(["first"], contains.Select(r => r.Key));

#if NET
        var dates = store.GetCollection<string, PlainDateRecord>(fixture.TestStore.AdjustCollectionName("converterfilters_serializer_dates"));
        await dates.EnsureCollectionDeletedAsync(Cancellation);
        await dates.EnsureCollectionExistsAsync(Cancellation);
        await dates.UpsertAsync(
        [
            new PlainDateRecord { Key = "jan", Day = new(2024, 1, 1), Vector = new float[] { 1, 0, 0, 0 } },
            new PlainDateRecord { Key = "jul", Day = new(2024, 7, 1), Vector = new float[] { 0, 1, 0, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(dates.Name);

        // The source serializer writes the date and the bounds as yyyyMMdd, which orders as the date.
        var after = await dates.GetAsync(r => r.Day > new DateOnly(2024, 6, 1), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var on = await dates.GetAsync(r => r.Day == new DateOnly(2024, 1, 1), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["jul"], after.Select(r => r.Key));
        Assert.Equal(["jan"], on.Select(r => r.Key));
#endif
    }

    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync(VectorStore store, string name)
    {
        var collection = store.GetCollection<string, Record>(fixture.TestStore.AdjustCollectionName(name));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(
        [
            new Record { Key = "first", Id = First, Upper = "foo", Tags = ["foo"], Vector = new float[] { 1, 0, 0, 0 } },
            new Record { Key = "empty", Id = Guid.Empty, Upper = "bar", Tags = ["bar"], Vector = new float[] { 0, 1, 0, 0 } },
            new Record { Key = "none", Id = Guid.Empty, Upper = null, Tags = [], Vector = new float[] { 0, 0, 1, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
        return collection;
    }

    internal sealed class GuidWithoutHyphens : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => Guid.ParseExact(reader.GetString() ?? "", "N");

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString("N"));
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1812", Justification = "The [JsonConverter] of a property creates it.")]
    internal sealed class UpperCase : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetString()?.ToLowerInvariant();

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToUpperInvariant());
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1812", Justification = "The [JsonConverter] of a property creates it.")]
    internal sealed class UpperCaseList : JsonConverter<IReadOnlyList<string>>
    {
        public override IReadOnlyList<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => JsonSerializer.Deserialize<List<string>>(ref reader)?.ConvertAll(t => t.ToLowerInvariant());

        public override void Write(Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, value.Select(t => t.ToUpperInvariant()));
    }

    // Stores the opposite of the value: a filter on the property alone would find the wrong records.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1812", Justification = "The [JsonConverter] of a property creates it.")]
    internal sealed class InvertedBool : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => !reader.GetBoolean();

        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
            => writer.WriteBooleanValue(!value);
    }

    // Stores null as the text "none": a comparison with null would not find the record.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1812", Justification = "The [JsonConverter] of a property creates it.")]
    internal sealed class NullAsText : JsonConverter<string?>
    {
        public override bool HandleNull => true;

        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetString() is "none" or null ? null : reader.GetString();

        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
            => writer.WriteStringValue(value ?? "none");
    }

#if NET
    internal sealed class DateWithoutDashes : JsonConverter<DateOnly>
    {
        public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => DateOnly.ParseExact(reader.GetString() ?? "", "yyyyMMdd", CultureInfo.InvariantCulture);

        public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
    }
#endif

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [JsonConverter(typeof(GuidWithoutHyphens))]
        [VectorStoreData(IsIndexed = true)]
        public Guid Id { get; set; }

        [JsonConverter(typeof(UpperCase))]
        [VectorStoreData(IsIndexed = true)]
        public string? Upper { get; set; }

        [JsonConverter(typeof(InvertedBool))]
        [VectorStoreData(IsIndexed = true)]
        public bool Flag { get; set; }

        [JsonConverter(typeof(NullAsText))]
        [VectorStoreData(IsIndexed = true)]
        public string? Named { get; set; }

        [JsonConverter(typeof(UpperCaseList))]
        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<string> Tags { get; set; } = [];

#if NET
        [JsonConverter(typeof(DateWithoutDashes))]
        [VectorStoreData(IsIndexed = true)]
        public DateOnly Day { get; set; }
#endif

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    public sealed class PlainRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public Guid Id { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

#if NET
    public sealed class PlainDateRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public DateOnly Day { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
#endif
}
