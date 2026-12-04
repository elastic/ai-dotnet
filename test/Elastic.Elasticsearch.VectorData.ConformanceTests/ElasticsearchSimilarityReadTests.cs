// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Mapping;
using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// A read of the mapping that fails once with an exception that is not a transport exception: the next search reads it again.
public class ElasticsearchSimilarityReadTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_failed_read_of_the_mapping_is_read_again()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_failed_read_of_the_mapping_is_read_again));
        var client = new FailingOnceClient(ElasticsearchTestStore.Instance.Client);
        using var collection = new ElasticsearchCollection<string, Record>(() => client, name);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new Record { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
        Assert.Equal(2, client.Reads);
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.DotProductSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    // The first read of the mapping throws an exception that is not a transport exception, as a bug or a broken response can.
    private sealed class FailingOnceClient(ElasticsearchClient client) : MockableElasticsearchClient(client, ownsClient: false)
    {
        public int Reads { get; private set; }

        public override Task<IReadOnlyDictionary<string, DenseVectorSimilarity?>> GetVectorSimilaritiesAsync(IndexName indexName, CancellationToken cancellationToken = default)
            => ++Reads == 1
                ? throw new InvalidOperationException("The first read fails.")
                : base.GetVectorSimilaritiesAsync(indexName, cancellationToken);
    }
}
