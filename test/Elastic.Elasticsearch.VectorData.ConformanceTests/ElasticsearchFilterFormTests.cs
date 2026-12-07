// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Linq.Expressions;

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// Forms of a filter that C# writes in more than one way: each finds the records C# finds.
public class ElasticsearchFilterFormTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly DateTime Created = new(2024, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    private static readonly Record[] Records =
    [
        new() { Key = "five", Count = 5, NullableCount = 5, NullableFlag = true, Price = 5.5m, Created = Created.AddDays(-1), Vector = new float[] { 1, 0, 0, 0 } },
        new() { Key = "seven", Count = 7, NullableCount = 7, NullableFlag = false, Price = 7.5m, Created = Created, Vector = new float[] { 0, 1, 0, 0 } },
        new() { Key = "nine", Count = 9, NullableCount = null, NullableFlag = null, Price = 9.5m, Created = Created.AddDays(1), Vector = new float[] { 0, 0, 1, 0 } },
    ];

    private static readonly int?[] NullAndFive = [null, 5];

    private static readonly int? NoCount = null;

    public static TheoryData<string> Filters => [.. FilterExpressions.Keys];

    private static readonly Dictionary<string, Expression<Func<Record, bool>>> FilterExpressions = new()
    {
        // The value on the left: 7 < r.Count is r.Count > 7.
        ["7 < Count"] = r => 7 < r.Count,
        ["7 <= Count"] = r => 7 <= r.Count,
        ["7 > Count"] = r => 7 > r.Count,
        ["7 >= Count"] = r => 7 >= r.Count,
        ["7.5 < Price"] = r => 7.5m < r.Price,
        ["7.5 >= Price"] = r => 7.5m >= r.Price,
        ["created < Created"] = r => Created < r.Created,
        ["created >= Created"] = r => Created >= r.Created,

        // A value compared with a nullable property: C# writes the 7 of r.NullableCount == 7 as Convert(7, int?).
        ["NullableCount == 7"] = r => r.NullableCount == 7,
        ["7 == NullableCount"] = r => 7 == r.NullableCount,
        ["NullableCount != 7"] = r => r.NullableCount != 7,
        ["NullableCount > 6"] = r => r.NullableCount > 6,
        ["6 < NullableCount"] = r => 6 < r.NullableCount,
        ["NullableFlag == true"] = r => r.NullableFlag == true,
        ["Contains NullableCount"] = r => new int?[] { 7 }.Contains(r.NullableCount),

        // null among the values of a Contains: the records without the value.
        ["Contains null"] = r => new int?[] { null }.Contains(r.NullableCount),
        ["Contains 7 and null"] = r => new int?[] { 7, null }.Contains(r.NullableCount),
        ["Contains captured null"] = r => NullAndFive.Contains(r.NullableCount),
        ["not Contains 7 and null"] = r => !new int?[] { 7, null }.Contains(r.NullableCount),

        // A range comparison with null, here a captured one, is false in C#, also for the records without the value; its negation
        // is true.
        ["NullableCount > null"] = r => r.NullableCount > NoCount,
        ["NullableCount <= null"] = r => r.NullableCount <= NoCount,
        ["null < NullableCount"] = r => NoCount < r.NullableCount,
        ["not NullableCount > null"] = r => !(r.NullableCount > NoCount),

        // The key is the _id of the document, which has no field for it.
        ["Key == seven"] = r => r.Key == "seven",
        ["Key != seven"] = r => r.Key != "seven",
        ["Contains Key"] = r => new[] { "five", "nine" }.Contains(r.Key),
        ["Key == seven and Count > 5"] = r => r.Key == "seven" && r.Count > 5,
    };

    [Theory]
    [MemberData(nameof(Filters))]
    public async Task A_filter_finds_the_records_CSharp_finds(string filter)
    {
        var collection = await CreateCollectionAsync();
        var expected = Records.Where(FilterExpressions[filter].Compile()).Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal).ToList();

        var actual = (await collection.GetAsync(FilterExpressions[filter], top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation))
            .Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal).ToList();

        Assert.Equal(expected, actual);
    }

    // Elasticsearch has no range on _id, which the key is.
    [Fact]
    public async Task A_range_on_the_key_throws_NotSupportedException()
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<long, LongKeyRecord>(fixture.TestStore.AdjustCollectionName("filterforms_longkey"));
        await collection.EnsureCollectionExistsAsync(Cancellation);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            async () => await collection.GetAsync(r => r.Key > 5, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation));

        Assert.Contains("_id", exception.Message, StringComparison.Ordinal);
    }

    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync()
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, Record>(fixture.TestStore.AdjustCollectionName("filterforms_2"));
        if (!await collection.CollectionExistsAsync(Cancellation))
        {
            await collection.EnsureCollectionExistsAsync(Cancellation);
            await collection.UpsertAsync(Records, Cancellation);
            await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
        }

        return collection;
    }

    public sealed class LongKeyRecord
    {
        [VectorStoreKey]
        public long Key { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public int Count { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public int? NullableCount { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public bool? NullableFlag { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public DateTime Created { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
