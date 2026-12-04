// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;
using Elastic.Transport;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// SemanticKernelConnectorCompatibility: the behavior of Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1, with the fixes
// for what 0.3.1 refused or got wrong.
public class ElasticsearchSemanticKernelConnectorCompatibilityTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // The Elasticsearch _score: (1 + cosine) / 2 for a cosine index. A threshold keeps the records whose _score is at least it.
    [Fact]
    public async Task SearchAsync_returns_the_Elasticsearch_score()
    {
        using var store = CreateVectorStore();
        var collection = await CreateCollectionAsync<VectorRecord>(store, nameof(SearchAsync_returns_the_Elasticsearch_score));
        await UpsertAsync(collection);

        var results = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 3, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same", "orthogonal", "opposite"], results.Select(r => r.Record.Key));
        Assert.Equal([1d, 0.5d, 0d], results.Select(r => Math.Round(r.Score!.Value, 2)));

        var filtered = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 3, new() { ScoreThreshold = 0.5 }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same", "orthogonal"], filtered.Select(r => r.Record.Key));
    }

    // The same on a collection created without a vector store, with the option of the collection.
    [Fact]
    public async Task SearchAsync_returns_the_Elasticsearch_score_with_the_collection_options()
    {
        using var collection = new ElasticsearchCollection<string, VectorRecord>(
            ElasticsearchTestStore.Instance.Client,
            fixture.TestStore.AdjustCollectionName(nameof(SearchAsync_returns_the_Elasticsearch_score_with_the_collection_options)),
            ownsClient: false,
            new() { SemanticKernelConnectorCompatibility = true });
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new VectorRecord { Key = "opposite", Vector = new float[] { -1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(0d, Math.Round(result.Score!.Value, 2));
    }

    // A dynamic collection returns the key as the string id of the document, also for a Guid key property.
    [Fact]
    public async Task Dynamic_collection_returns_the_key_as_a_string()
    {
        using var store = CreateVectorStore();
        VectorStoreCollectionDefinition definition = new()
        {
            Properties =
            [
                new VectorStoreKeyProperty("Key", typeof(Guid)),
                new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), 4)
            ]
        };
        var key = new Guid("11111111-2222-3333-4444-555555555555");
        using var collection = store.GetDynamicCollection(fixture.TestStore.AdjustCollectionName(nameof(Dynamic_collection_returns_the_key_as_a_string)), definition);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new Dictionary<string, object?> { ["Key"] = key, ["Vector"] = new ReadOnlyMemory<float>([1, 0, 0, 0]) }, Cancellation);

        var record = await collection.GetAsync(key, cancellationToken: Cancellation);

        Assert.Equal(key.ToString(), Assert.IsType<string>(record!["Key"]));
    }

    // An index kind or a distance function Elasticsearch does not support throws InvalidOperationException.
    [Fact]
    public async Task Unsupported_index_kind_or_distance_function_throws_InvalidOperationException()
    {
        using var store = CreateVectorStore();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateDynamicCollectionAsync(store, "unsupported_distance_function", DistanceFunction.ManhattanDistance, IndexKind.Hnsw));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateDynamicCollectionAsync(store, "unsupported_index_kind", DistanceFunction.CosineSimilarity, IndexKind.Dynamic));
    }

    // A new index for DotProductSimilarity uses dot_product, and the score is its _score: (1 + dot) / 2.
    [Fact]
    public async Task DotProductSimilarity_creates_a_dot_product_index()
    {
        using var store = CreateVectorStore();
        var collection = await CreateCollectionAsync<DotProductRecord>(store, nameof(DotProductSimilarity_creates_a_dot_product_index));
        await collection.UpsertAsync(
        [
            new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } },
            new DotProductRecord { Key = "orthogonal", Vector = new float[] { 0, 1, 0, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

        Assert.Contains("\"similarity\":\"dot_product\"", await GetMappingAsync(collection.Name), StringComparison.Ordinal);

        var results = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal([1d, 0.5d], results.Select(r => Math.Round(r.Score!.Value, 2)));
    }

    // A vector property without a distance function gets int8_hnsw, whatever its index kind.
    [Fact]
    public async Task Index_kind_without_distance_function_creates_int8_hnsw()
    {
        using var store = CreateVectorStore();
        var name = await CreateDynamicCollectionAsync(store, nameof(Index_kind_without_distance_function_creates_int8_hnsw), distanceFunction: null, IndexKind.Hnsw);

        Assert.Contains("\"type\":\"int8_hnsw\"", await GetMappingAsync(name), StringComparison.Ordinal);
    }

    // What 0.3.1 refused or got wrong keeps working: r => true, a filter on a Guid, a distance function without an index
    // kind, and a search for more than 10 records.
    [Fact]
    public async Task Fixes_of_this_version_stay()
    {
        using var store = CreateVectorStore();
        var collection = await CreateCollectionAsync<FilterRecord>(store, nameof(Fixes_of_this_version_stay));
        var id = new Guid("11111111-2222-3333-4444-555555555555");
        await collection.UpsertAsync(
            Enumerable.Range(1, 15).Select(i => new FilterRecord { Key = $"r{i}", Id = i == 1 ? id : Guid.Empty, Vector = new float[] { 1, i / 10f, 0, 0 } }),
            Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

        Assert.Equal(15, await collection.GetAsync(r => true, top: 100, cancellationToken: Cancellation).CountAsync(Cancellation));
        Assert.Equal("r1", (await collection.GetAsync(r => r.Id == id, top: 10, cancellationToken: Cancellation).SingleAsync(Cancellation)).Key);
        Assert.Equal(15, await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 15, cancellationToken: Cancellation).CountAsync(Cancellation));
    }

    private static ElasticsearchVectorStore CreateVectorStore()
        => ElasticsearchTestStore.Instance.GetVectorStore(new() { SemanticKernelConnectorCompatibility = true });

    private async Task<VectorStoreCollection<string, TRecord>> CreateCollectionAsync<TRecord>(ElasticsearchVectorStore store, string name)
        where TRecord : class
    {
        var collection = store.GetCollection<string, TRecord>(fixture.TestStore.AdjustCollectionName(name));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        return collection;
    }

    private async Task<string> CreateDynamicCollectionAsync(ElasticsearchVectorStore store, string name, string? distanceFunction, string? indexKind)
    {
        VectorStoreCollectionDefinition definition = new()
        {
            Properties =
            [
                new VectorStoreKeyProperty("Key", typeof(string)),
                new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), 4) { DistanceFunction = distanceFunction, IndexKind = indexKind }
            ]
        };

        using var collection = store.GetDynamicCollection(fixture.TestStore.AdjustCollectionName(name), definition);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        return collection.Name;
    }

    private static async Task UpsertAsync(VectorStoreCollection<string, VectorRecord> collection)
    {
        await collection.UpsertAsync(
        [
            new VectorRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } },
            new VectorRecord { Key = "orthogonal", Vector = new float[] { 0, 1, 0, 0 } },
            new VectorRecord { Key = "opposite", Vector = new float[] { -1, 0, 0, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
    }

    private static async Task<string> GetMappingAsync(string index)
        => (await ElasticsearchTestStore.Instance.Client.Transport.RequestAsync<StringResponse>(Transport.HttpMethod.GET, $"/{index}/_mapping", Cancellation)).Body;

    public sealed class VectorRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    public sealed class DotProductRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.DotProductSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    public sealed class FilterRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public Guid Id { get; set; }

        // A distance function without an index kind, which 0.3.1 refused (#27).
        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
