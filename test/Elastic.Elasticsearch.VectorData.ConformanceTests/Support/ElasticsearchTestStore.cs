// Copyright (c) Microsoft. All rights reserved.

using System.Linq.Expressions;
using System.Text.Json.Serialization;

using DotNet.Testcontainers.Containers;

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

    // The image of every Elasticsearch container of the tests.
    public const string Image = "docker.elastic.co/elasticsearch/elasticsearch:8.19.26";

    public static ElasticsearchTestStore Instance { get; } = new();

    // Security off, over HTTP; the builder then waits for Elasticsearch over HTTP too.
    private readonly ElasticsearchContainer _container = new ElasticsearchBuilder(Image)
        .WithEnvironment("discovery.type", "single-node")
        .WithEnvironment("xpack.security.enabled", "false")
        .WithEnvironment("xpack.security.http.ssl.enabled", "false")
        .WithEnvironment("xpack.license.self_generated.type", "trial")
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

    // Elasticsearch makes writes and deletes visible to searches at the next refresh.
    public Task RefreshAsync(string index) => ElasticsearchRequests.RefreshAsync(Client, index);

    // Refresh the index first, or the wait can count records that are deleted and miss records that are written.
    public override async Task WaitForDataAsync<TKey, TRecord>(
        VectorStoreCollection<TKey, TRecord> collection,
        int recordCount,
        Expression<Func<TRecord, bool>>? filter = null,
        Expression<Func<TRecord, object?>>? vectorProperty = null,
        int? vectorSize = null,
        object? dummyVector = null)
    {
        await RefreshAsync(collection.Name);
        await base.WaitForDataAsync(collection, recordCount, filter, vectorProperty, vectorSize, dummyVector);
    }

    // One container for the whole run. The test store stops when no test class uses it, as between two classes of a run in
    // sequence, and starts again for the next class, so the container stays until ElasticsearchContainerFixture removes it.
    protected override async Task StartAsync()
    {
        if (_container.State != TestcontainersStates.Running)
        {
            await _container.StartAsync();
        }

        var settings = new ElasticsearchClientSettings(
                new SingleNodePool(new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(HttpPort)}")),
                (_, s) => new DefaultSourceSerializer(s, o => o.DefaultIgnoreCondition = JsonIgnoreCondition.Never))
            .EnableDebugMode();
        _client = new ElasticsearchClient(settings);

        // The client is shared, it's not owned by the vector store.
        DefaultVectorStore = new ElasticsearchVectorStore(_client, ownsClient: false);
    }

    protected override Task StopAsync()
    {
        _client?.ElasticsearchClientSettings.Dispose();
        return Task.CompletedTask;
    }

    // Removes the container at the end of the run, which Testcontainers leaves on the machine when its resource reaper is off.
    public ValueTask DisposeContainerAsync() => _container.DisposeAsync();
}
