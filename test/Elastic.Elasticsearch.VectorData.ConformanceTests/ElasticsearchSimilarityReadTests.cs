// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Mapping;
using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;
using Elastic.Transport;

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
        var client = new FailingOnceClient(ElasticsearchTestStore.Instance.Client, new InvalidOperationException("The first read fails."));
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

    // A read that fails in the transport, as a timeout or a 503 does, on an index of Elastic.SemanticKernel.Connectors.Elasticsearch
    // 0.3.1: the search fails, instead of scoring by a similarity the index may not have, and the next search reads again.
    [Fact]
    public async Task A_read_of_the_mapping_that_fails_in_the_transport_fails_the_search()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_read_of_the_mapping_that_fails_in_the_transport_fails_the_search));
        var store = ElasticsearchTestStore.Instance;
        await store.Client.Indices.DeleteAsync(name, r => r.IgnoreUnavailable(true), Cancellation);
        await store.Client.Transport.RequestAsync<StringResponse>(
            Transport.HttpMethod.PUT,
            $"/{name}",
            PostData.String(/*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":true,"similarity":"dot_product","index_options":{"type":"flat"}}}}}"""),
            Cancellation);

        var client = new FailingOnceClient(store.Client, new TransportException("The service is unavailable."));
        using var collection = new ElasticsearchCollection<string, Record>(() => client, name);
        await collection.UpsertAsync(new Record { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await store.RefreshAsync(name);

        await Assert.ThrowsAsync<VectorStoreException>(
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
    private sealed class FailingOnceClient(ElasticsearchClient client, Exception exception) : MockableElasticsearchClient(client, ownsClient: false)
    {
        public int Reads { get; private set; }

        public override Task<IReadOnlyDictionary<string, DenseVectorSimilarity?>> GetVectorSimilaritiesAsync(IndexName indexName, CancellationToken cancellationToken = default)
            => ++Reads == 1
                ? throw exception
                : base.GetVectorSimilaritiesAsync(indexName, cancellationToken);
    }
}
