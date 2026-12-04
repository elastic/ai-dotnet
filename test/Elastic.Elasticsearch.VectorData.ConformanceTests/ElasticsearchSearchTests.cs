// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// Searches the conformance tests do not cover: they never hold more than 10 records in a collection.
public class ElasticsearchSearchTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private const int RecordCount = 15;

    [Fact]
    public async Task SearchAsync_returns_top_records_above_10()
    {
        var collection = await CreateCollectionAsync(nameof(SearchAsync_returns_top_records_above_10));

        var results = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: RecordCount, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(RecordCount, results.Count);
    }

    [Fact]
    public async Task SearchAsync_returns_top_records_after_Skip()
    {
        var collection = await CreateCollectionAsync(nameof(SearchAsync_returns_top_records_after_Skip));

        var results = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 10, new() { Skip = 5 }, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(10, results.Count);
        Assert.Equal(Enumerable.Range(6, 10).Select(i => $"r{i}"), results.Select(r => r.Record.Key));
    }

    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync(string name)
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, Record>(fixture.TestStore.AdjustCollectionName(name));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);

        // The further the record, the lower its similarity to [1, 0, 0, 0].
        var records = Enumerable.Range(1, RecordCount).Select(i => new Record { Key = $"r{i}", Vector = new float[] { 1, i / 10f, 0, 0 } }).ToList();
        await collection.UpsertAsync(records, Cancellation);

        // Not WaitForDataAsync: it waits for a search that returns every record, which is what the tests check.
        await ElasticsearchTestStore.Instance.Client.Indices.RefreshAsync(collection.Name, Cancellation);

        return collection;
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Hnsw)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
