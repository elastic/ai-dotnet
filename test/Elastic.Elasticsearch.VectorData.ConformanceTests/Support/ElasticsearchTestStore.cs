// Copyright (c) Microsoft. All rights reserved.

using System.Linq.Expressions;
using System.Text.Json.Serialization;

using DotNet.Testcontainers.Builders;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Serialization;
using Elastic.Transport;

using Microsoft.Extensions.VectorData;

using Testcontainers.Elasticsearch;

using VectorData.ConformanceTests.Support;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

#pragma warning disable CA1001 // Type owns disposable fields but is not disposable

internal sealed class ElasticsearchTestStore : TestStore
{
    private const ushort HttpPort = 9200;

    public static ElasticsearchTestStore Instance { get; } = new();

    private readonly ElasticsearchContainer _container = new ElasticsearchBuilder("docker.elastic.co/elasticsearch/elasticsearch:8.19.26")
        .WithEnvironment("discovery.type", "single-node")
        .WithEnvironment("xpack.security.enabled", "false")
        .WithEnvironment("xpack.license.self_generated.type", "trial")
        // The default wait of the builder needs security on; with security off, wait for the cluster health over HTTP.
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(HttpPort).ForPath("/_cluster/health?wait_for_status=yellow")))
        .Build();

    private ElasticsearchClient? _client;

    public ElasticsearchClient Client => _client ?? throw new InvalidOperationException("Not initialized");

    public ElasticsearchVectorStore GetVectorStore(ElasticsearchVectorStoreOptions options)
        => new(Client, ownsClient: false, options);

    private ElasticsearchTestStore()
    {
    }

    // Elasticsearch index names must be lowercase.
#pragma warning disable CA1308 // Normalize strings to uppercase
    public override string AdjustCollectionName(string baseName) => baseName.ToLowerInvariant();
#pragma warning restore CA1308

    // The scores are the Elasticsearch _score, not the value of the distance function (#28), so a threshold can't be compared with them.
    public override bool SupportsScoreThreshold => false;

    // Elasticsearch makes writes and deletes visible to searches at the next refresh: refresh the index first, or the wait can
    // count records that are deleted and miss records that are written.
    public override async Task WaitForDataAsync<TKey, TRecord>(
        VectorStoreCollection<TKey, TRecord> collection,
        int recordCount,
        Expression<Func<TRecord, bool>>? filter = null,
        Expression<Func<TRecord, object?>>? vectorProperty = null,
        int? vectorSize = null,
        object? dummyVector = null)
    {
        await Client.Indices.RefreshAsync(collection.Name);
        await base.WaitForDataAsync(collection, recordCount, filter, vectorProperty, vectorSize, dummyVector);
    }

    protected override async Task StartAsync()
    {
        await _container.StartAsync();

        var settings = new ElasticsearchClientSettings(
                new SingleNodePool(new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(HttpPort)}")),
                (_, s) => new DefaultSourceSerializer(s, o => o.DefaultIgnoreCondition = JsonIgnoreCondition.Never))
            .EnableDebugMode();
        _client = new ElasticsearchClient(settings);

        // The client is shared, it's not owned by the vector store.
        DefaultVectorStore = new ElasticsearchVectorStore(_client, ownsClient: false);
    }

    protected override async Task StopAsync()
    {
        _client?.ElasticsearchClientSettings.Dispose();
        await _container.StopAsync();
    }
}
