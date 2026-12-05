// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Linq.Expressions;

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// Contains and Any on a list property, for each element type. A list is indexed as keyword, so an element compares as the text the
// source serializer stored.
public class ElasticsearchListFilterTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly Guid FirstGuid = new("6f9619ff-8b86-d011-b42d-00c04fc964ff");
    private static readonly Guid SecondGuid = new("11111111-2222-3333-4444-555555555555");
#if NET
    private static readonly DateOnly FirstDate = new(2024, 1, 1);
    private static readonly DateOnly SecondDate = new(2024, 6, 1);
    private static readonly TimeOnly WholeTime = new(10, 0, 0);
    private static readonly TimeOnly FractionTime = new(10, 0, 0, 123);
#endif
    private static readonly DateTime UtcTime = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTimeOffset OffsetTime = new(2024, 1, 1, 10, 0, 0, TimeSpan.FromHours(2));

    private static readonly string[] StringValues = ["a", "A"];
    private static readonly int[] IntValues = [5, 0];
    private static readonly long[] LongValues = [long.MaxValue];
    private static readonly bool[] BoolValues = [false];
    private static readonly Guid[] GuidValues = [FirstGuid];
#if NET
    private static readonly DateOnly[] DateOnlyValues = [FirstDate];
    private static readonly TimeOnly[] TimeOnlyValues = [FractionTime];
#endif
    private static readonly DateTime[] DateTimeValues = [UtcTime];
    private static readonly DateTimeOffset[] DateTimeOffsetValues = [OffsetTime];
    private static readonly decimal[] DecimalValues = [8.5m];

    // Values whose text in a query differs from the text the source serializer stores: 100.0 and 1E+20 for numbers the query
    // writes as 100 and 1e20, the float 0.1 as the double nearest to it, and an ulong above long.MaxValue.
    private static readonly float[] FloatValues = [0.1f, 100f];
    private static readonly double[] DoubleValues = [0.1, 1e20];
    private static readonly ulong[] ULongValues = [ulong.MaxValue];

    private static readonly Record[] Records =
    [
        new()
        {
            Key = "first",
            Strings = ["a", "a b"],
            Ints = [-1, 5],
            Longs = [long.MaxValue],
            Shorts = [7],
            UInts = [uint.MaxValue],
            Bools = [true],
            Guids = [FirstGuid],
#if NET
            DateOnlys = [FirstDate],
            TimeOnlys = [WholeTime],
#endif
            DateTimes = [UtcTime],
            DateTimeOffsets = [OffsetTime],
            Decimals = [8.50m],
            Floats = [1.5f, 0.1f],
            Doubles = [0.1, 100.0],
            ULongs = [ulong.MaxValue],
            Bytes = [1, 2],
            Vector = new float[] { 1, 0, 0, 0 }
        },
        new()
        {
            Key = "second",
            Strings = ["A"],
            Ints = [0, int.MaxValue],
            Longs = [-5],
            Shorts = [-7],
            UInts = [0],
            Bools = [false],
            Guids = [SecondGuid],
#if NET
            DateOnlys = [SecondDate],
            TimeOnlys = [FractionTime],
#endif
            DateTimes = [UtcTime.AddMilliseconds(120)],
            DateTimeOffsets = [OffsetTime.AddMilliseconds(500)],
            Decimals = [10m],
            Floats = [100f, 1e20f],
            Doubles = [1.5, 1e20],
            ULongs = [0],
            Vector = new float[] { 0, 1, 0, 0 }
        },
        new() { Key = "empty", Vector = new float[] { 0, 0, 1, 0 } },
    ];

    public static TheoryData<string> Filters => [.. FilterExpressions.Keys];

    private static readonly Dictionary<string, Expression<Func<Record, bool>>> FilterExpressions = new()
    {
        ["string Contains"] = r => r.Strings.Contains("a"),
        ["string Contains, other case"] = r => r.Strings.Contains("A"),
        ["string Contains, with a space"] = r => r.Strings.Contains("a b"),
        ["string Any"] = r => r.Strings.Any(x => StringValues.Contains(x)),
        ["int Contains"] = r => r.Ints.Contains(-1),
        ["int Contains MaxValue"] = r => r.Ints.Contains(int.MaxValue),
        ["int Any"] = r => r.Ints.Any(x => IntValues.Contains(x)),
        ["long Contains MaxValue"] = r => r.Longs.Contains(long.MaxValue),
        ["long Any"] = r => r.Longs.Any(x => LongValues.Contains(x)),
        ["short Contains"] = r => r.Shorts.Contains((short)-7),
        ["uint Contains MaxValue"] = r => r.UInts.Contains(uint.MaxValue),
        ["bool Contains"] = r => r.Bools.Contains(true),
        ["bool Any"] = r => r.Bools.Any(x => BoolValues.Contains(x)),
        ["Guid Contains"] = r => r.Guids.Contains(SecondGuid),
        ["Guid Any"] = r => r.Guids.Any(x => GuidValues.Contains(x)),
#if NET
        ["DateOnly Contains"] = r => r.DateOnlys.Contains(SecondDate),
        ["DateOnly Any"] = r => r.DateOnlys.Any(x => DateOnlyValues.Contains(x)),
        ["TimeOnly Contains"] = r => r.TimeOnlys.Contains(WholeTime),
        ["TimeOnly Any, with a fraction"] = r => r.TimeOnlys.Any(x => TimeOnlyValues.Contains(x)),
#endif
        ["float Any"] = r => r.Floats.Any(x => FloatValues.Contains(x)),
        ["double Any"] = r => r.Doubles.Any(x => DoubleValues.Contains(x)),
        ["ulong Any"] = r => r.ULongs.Any(x => ULongValues.Contains(x)),
    };

    public static TheoryData<string> DateAndDecimalFilters => [.. DateAndDecimalFilterExpressions.Keys];

    // The type of the values of each filter, as 0.3.1 names it.
    private static readonly Dictionary<string, string> DateAndDecimalFilterTypes = new()
    {
        ["DateTime Contains"] = "DateTime",
        ["DateTime Any"] = "DateTime",
        ["DateTimeOffset Contains"] = "DateTimeOffset",
        ["DateTimeOffset Any"] = "DateTimeOffset",
        ["decimal Contains"] = "Decimal",
        ["decimal Any"] = "Decimal",
    };

    // The text of a date or a decimal can differ for equal values: another offset or kind, or 8.50 for 8.5.
    private static readonly Dictionary<string, Expression<Func<Record, bool>>> DateAndDecimalFilterExpressions = new()
    {
        ["DateTime Contains"] = r => r.DateTimes.Contains(UtcTime),
        ["DateTime Any"] = r => r.DateTimes.Any(x => DateTimeValues.Contains(x)),
        ["DateTimeOffset Contains"] = r => r.DateTimeOffsets.Contains(OffsetTime),
        ["DateTimeOffset Any"] = r => r.DateTimeOffsets.Any(x => DateTimeOffsetValues.Contains(x)),
        ["decimal Contains"] = r => r.Decimals.Contains(8.5m),
        ["decimal Any"] = r => r.Decimals.Any(x => DecimalValues.Contains(x)),
    };

    // The keys of the records the filter returns, against the keys of the records C# returns for it.
    [Theory]
    [MemberData(nameof(Filters))]
    public async Task Contains_and_Any_on_a_list_return_what_CSharp_returns(string filter)
    {
        var collection = await CreateCollectionAsync();
        var expected = Records.Where(FilterExpressions[filter].Compile()).Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal).ToList();

        var actual = (await collection.GetAsync(FilterExpressions[filter], top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation))
            .Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal).ToList();

        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(DateAndDecimalFilters))]
    public async Task Contains_and_Any_on_a_list_of_dates_or_decimals_throw_NotSupportedException(string filter)
    {
        var collection = await CreateCollectionAsync();

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(DateAndDecimalFilterExpressions[filter], top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
    }

    // With SemanticKernelConnectorCompatibility the filters on a list of dates or decimals throw the exception and the message of
    // 0.3.1, whose request could not take these values.
    [Theory]
    [MemberData(nameof(DateAndDecimalFilters))]
    public async Task Compatibility_throws_the_message_of_0_3_1_for_a_list_of_dates_or_decimals(string filter)
    {
        var name = (await CreateCollectionAsync()).Name;
        var collection = ElasticsearchTestStore.Instance.GetVectorStore(new() { SemanticKernelConnectorCompatibility = true }).GetCollection<string, Record>(name);
        var type = DateAndDecimalFilterTypes[filter];

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(DateAndDecimalFilterExpressions[filter], top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal($"Unsupported value type '{type}'.", exception.Message);
    }

    // Elasticsearch does not index the null elements of a list, so no query finds a record by one: a null among the values throws
    // before the request.
    [Fact]
    public async Task Any_with_null_among_the_values_throws_NotSupportedException_before_the_request()
    {
        var name = (await CreateCollectionAsync()).Name;
        var client = new CountingElasticsearchClient(ElasticsearchTestStore.Instance.Client);
        using var collection = new ElasticsearchCollection<string, Record>(() => client, name);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Strings.Any(x => ValuesWithNull.Contains(x)), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Strings.Any(x => new[] { "a", null }.Contains(x)), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal(0, client.Searches);
    }

    private static readonly string?[] ValuesWithNull = ["a", null];

    // An array created with its length, as new int[2], holds default values, and the expression holds only its length: Any
    // throws instead of sending the length as a value.
    [Fact]
    public async Task Any_with_an_array_created_with_its_length_throws_NotSupportedException()
    {
        var collection = await CreateCollectionAsync();

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Ints.Any(x => new int[2].Contains(x)), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Strings.Any(x => new string[1].Contains(x)), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
    }

    // A byte[] property is stored as base64 text, so Elasticsearch has no element of it to compare: Any on it throws, where it
    // found no record.
    [Fact]
    public async Task Any_on_a_byte_array_property_throws_NotSupportedException()
    {
        var collection = await CreateCollectionAsync();

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Bytes.Any(x => ByteValues.Contains(x)), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
    }

    private static readonly byte[] ByteValues = [1];

    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync()
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, Record>("listfilters");
        if (!await collection.CollectionExistsAsync(Cancellation))
        {
            await collection.EnsureCollectionExistsAsync(Cancellation);
            await collection.UpsertAsync(Records, Cancellation);
            await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
        }

        return collection;
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<string> Strings { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<int> Ints { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<long> Longs { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<short> Shorts { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<uint> UInts { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<bool> Bools { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<Guid> Guids { get; set; } = [];

#if NET
        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<DateOnly> DateOnlys { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<TimeOnly> TimeOnlys { get; set; } = [];

#endif
        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<DateTime> DateTimes { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<DateTimeOffset> DateTimeOffsets { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<decimal> Decimals { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<float> Floats { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<double> Doubles { get; set; } = [];

        [VectorStoreData(IsIndexed = true)]
        public IReadOnlyList<ulong> ULongs { get; set; } = [];

        // A byte[] on purpose: the serializer writes it as base64 text.
#pragma warning disable CA1819 // Properties should not return arrays
        [VectorStoreData(IsIndexed = true)]
        public byte[] Bytes { get; set; } = [];
#pragma warning restore CA1819

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
