// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Linq.Expressions;

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// A data property with neither IsIndexed nor IsFullTextIndexed is a keyword field that is not indexed, whatever its type: a
// filter would compare text, or find nothing. Every form of filter on it throws, and names IsIndexed.
public class ElasticsearchNotIndexedFilterTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly DateTime Created = new(2024, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    public static TheoryData<string> Filters => [.. FilterExpressions.Keys];

    private static readonly Dictionary<string, Expression<Func<Record, bool>>> FilterExpressions = new()
    {
        ["Created == created"] = r => r.Created == Created,
        ["Created > created"] = r => r.Created > Created,
        ["Plain > 9"] = r => r.Plain > 9,
        ["Plain != 9"] = r => r.Plain != 9,
        ["Name == null"] = r => r.Name == null,
        ["Flag"] = r => r.Flag,
        ["Contains Plain"] = r => new[] { 9, 10 }.Contains(r.Plain),
        ["Tags Contains"] = r => r.Tags.Contains("a"),
        ["Tags Any"] = r => r.Tags.Any(t => new[] { "a" }.Contains(t)),
    };

    [Theory]
    [MemberData(nameof(Filters))]
    public async Task A_filter_on_a_property_that_is_not_indexed_throws(string filter)
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, Record>(fixture.TestStore.AdjustCollectionName("notindexedfilters"));
        if (!await collection.CollectionExistsAsync(Cancellation))
        {
            await collection.EnsureCollectionExistsAsync(Cancellation);
            await collection.UpsertAsync(
            [
                new Record { Key = "first", Created = Created, Plain = 9, Name = "a", Flag = true, Tags = ["a"], Vector = new float[] { 1, 0, 0, 0 } },
                new Record { Key = "second", Created = Created.AddDays(1), Plain = 10, Name = "b", Flag = false, Tags = ["b"], Vector = new float[] { 0, 1, 0, 0 } },
            ], Cancellation);
            await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
        }

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            async () => await collection.GetAsync(FilterExpressions[filter], top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation));

        Assert.Contains("IsIndexed", exception.Message, StringComparison.Ordinal);
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData]
        public DateTime Created { get; set; }

        [VectorStoreData]
        public int Plain { get; set; }

        [VectorStoreData]
        public string? Name { get; set; }

        [VectorStoreData]
        public bool Flag { get; set; }

        [VectorStoreData]
        public IReadOnlyList<string> Tags { get; set; } = [];

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
