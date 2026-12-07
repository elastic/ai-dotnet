// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Text.Json.Nodes;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// rescore_vector came with Elasticsearch 8.18, and 8.17 answers 400 for it: a search sends it only to a server that takes it.
public class ElasticsearchRescoreVectorTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("8.17.3", false)]
    [InlineData("8.18.0", true)]
    [InlineData("8.19.26", true)]
    [InlineData("9.0.0-SNAPSHOT", true)]
    [InlineData("7.17.29", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void The_versions_from_8_18_take_rescore_vector(string? version, bool takes)
        => Assert.Equal(takes, MockableElasticsearchClient.TakesRescoreVector(version));

    // The server of the tests takes it, and the client reads its version once; a client that does not take it searches without it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_search_sends_rescore_vector_to_a_server_that_takes_it(bool takes)
    {
        var name = fixture.TestStore.AdjustCollectionName($"rescore_{takes}");
        var versionReads = 0;
        var settings = new ElasticsearchClientSettings(ElasticsearchTestStore.Instance.Client.ElasticsearchClientSettings.NodePool.Nodes.First().Uri)
            .OnRequestCompleted(call =>
            {
                if (call.HttpMethod == Elastic.Transport.HttpMethod.GET && call.Uri?.AbsolutePath == "/")
                {
                    Interlocked.Increment(ref versionReads);
                }
            });
        var client = new KnnClient(new ElasticsearchClient(settings), takes ? null : false);
        using var collection = new ElasticsearchCollection<string, Record>(() => client, name);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new Record { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var first = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);
        var second = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(["same", "same"], new[] { first.Record.Key, second.Record.Key });
        Assert.Equal(takes ? [3f, 3f] : [null, null], client.Oversamples);
        Assert.Equal(takes ? 1 : 0, versionReads);
    }

    // Records the oversample of each kNN search; answers for the server where takes is set.
    private sealed class KnnClient(ElasticsearchClient client, bool? takes) : MockableElasticsearchClient(client, ownsClient: true)
    {
        public List<float?> Oversamples { get; } = [];

        public override Task<bool> TakesRescoreVectorAsync(CancellationToken cancellationToken = default)
            => takes is { } value ? Task.FromResult(value) : base.TakesRescoreVectorAsync(cancellationToken);

        public override Task<IReadOnlyCollection<Hit<JsonObject>>> SearchAsync(
            IndexName indexName, Query query, ICollection<SortOptions>? sort, Fields? sourceExcludes, int? from, int? size, CancellationToken cancellationToken = default)
        {
            Oversamples.Add(query.Knn?.RescoreVector?.Oversample);
            return base.SearchAsync(indexName, query, sort, sourceExcludes, from, size, cancellationToken);
        }
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
