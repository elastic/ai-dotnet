// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Clients.Elasticsearch;
using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;
using Elastic.Transport;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// The read of the mapping when it fails, when its search is cancelled, and when the vector field comes during the search.
public class ElasticsearchSimilarityReadTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // A read of the mapping that fails once with an exception that is not a transport exception: the next search reads it again.
    [Fact]
    public async Task A_failed_read_of_the_mapping_is_read_again()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_failed_read_of_the_mapping_is_read_again));
        var failure = new InvalidOperationException("The first read fails.");
        var client = new FailingOnceClient(ElasticsearchTestStore.Instance.Client, failure);
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Same(failure, exception);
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
        await ElasticsearchRequests.CreateIndexAsync(store.Client, name, ElasticsearchRequests.DotProductIndex);

        var failure = new TransportException("The service is unavailable.");
        var client = new FailingOnceClient(store.Client, failure);
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await store.RefreshAsync(name);

        var exception = await Assert.ThrowsAsync<VectorStoreException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Same(failure, exception.InnerException);
        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
        Assert.Equal(2, client.Reads);
    }

    // A search cancelled while its read of the mapping runs: the search stops at once, and its read with it.
    [Fact]
    public async Task A_search_cancelled_during_the_read_of_the_mapping_stops_at_once()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_search_cancelled_during_the_read_of_the_mapping_stops_at_once));
        var client = new SlowClient(ElasticsearchTestStore.Instance.Client, TimeSpan.FromSeconds(30));
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: cancellation.Token).ToListAsync(Cancellation).AsTask());

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The search stopped after {watch.Elapsed}.");
    }

    // The first document creates the field between the read of the mapping and the search: the search finds records for a mapping
    // without the field, so it reads the mapping again before the scores, and scores by the similarity of the field.
    [Fact]
    public async Task A_field_that_comes_during_the_search_scores_by_its_similarity()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_field_that_comes_during_the_search_scores_by_its_similarity));
        var client = new FieldLessFirstReadClient(ElasticsearchTestStore.Instance.Client);
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);
        await ElasticsearchRequests.CreateVectorIndexAsync(ElasticsearchTestStore.Instance.Client, name, "dot_product");

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
        Assert.Equal(2, client.Reads);
    }

    // The same with a similarity the distance function cannot score: the search throws, as on an index that had the field before.
    [Fact]
    public async Task A_field_that_comes_during_the_search_is_checked()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_field_that_comes_during_the_search_is_checked));
        var client = new FieldLessFirstReadClient(ElasticsearchTestStore.Instance.Client);
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);
        await ElasticsearchRequests.CreateVectorIndexAsync(ElasticsearchTestStore.Instance.Client, name, "cosine");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("'cosine'", exception.Message, StringComparison.Ordinal);
        Assert.Equal(2, client.Reads);
    }


    // Every read of the mapping takes a while before it answers.
    private sealed class SlowClient(ElasticsearchClient client, TimeSpan delay) : CountingElasticsearchClient(client)
    {
        protected override async Task<string> ReadFieldMappingsAsync(string indexName, IEnumerable<string> fieldNames, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            return await base.ReadFieldMappingsAsync(indexName, fieldNames, cancellationToken);
        }
    }

    // The first read of the mapping finds no vector field, as a read before the first document of an index whose field comes from it.
    private sealed class FieldLessFirstReadClient(ElasticsearchClient client) : CountingElasticsearchClient(client)
    {
        protected override Task<string> ReadFieldMappingsAsync(string indexName, IEnumerable<string> fieldNames, CancellationToken cancellationToken)
            => Reads == 1
                ? Task.FromResult(ElasticsearchRequests.FieldMappingsWithoutFields(indexName))
                : base.ReadFieldMappingsAsync(indexName, fieldNames, cancellationToken);
    }

    // The first read of the mapping throws the exception the test gives: a transport exception, as a timeout or a 503 gives, or
    // another one, as a bug or a broken response can.
    private sealed class FailingOnceClient(ElasticsearchClient client, Exception exception) : CountingElasticsearchClient(client)
    {
        protected override Task<string> ReadFieldMappingsAsync(string indexName, IEnumerable<string> fieldNames, CancellationToken cancellationToken)
            => Reads == 1
                ? throw exception
                : base.ReadFieldMappingsAsync(indexName, fieldNames, cancellationToken);
    }
}
