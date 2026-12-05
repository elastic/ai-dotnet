// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;
using Elastic.Transport;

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

    [Fact]
    public async Task HybridSearchAsync_returns_top_records_above_10()
    {
        var collection = await CreateCollectionAsync(nameof(HybridSearchAsync_returns_top_records_above_10));

        var results = await ((IKeywordHybridSearchable<Record>)collection).HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["foo"], top: RecordCount, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(RecordCount, results.Select(r => r.Record.Key).Distinct().Count());
    }

    [Fact]
    public async Task HybridSearchAsync_returns_top_records_after_Skip()
    {
        var collection = await CreateCollectionAsync(nameof(HybridSearchAsync_returns_top_records_after_Skip));

        var all = await ((IKeywordHybridSearchable<Record>)collection).HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["foo"], top: RecordCount, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var results = await ((IKeywordHybridSearchable<Record>)collection).HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["foo"], top: 10, new() { Skip = 5 }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal(all.Skip(5).Take(10).Select(r => r.Record.Key), results.Select(r => r.Record.Key));
    }

    // A hybrid search scores with reciprocal rank fusion, which a threshold on the distance function cannot be compared with.
    [Fact]
    public async Task HybridSearchAsync_throws_NotSupportedException_for_a_score_threshold()
    {
        var collection = await CreateCollectionAsync(nameof(HybridSearchAsync_throws_NotSupportedException_for_a_score_threshold));
        var hybrid = (IKeywordHybridSearchable<Record>)collection;

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => hybrid.HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["foo"], top: 1, new() { ScoreThreshold = 0.5 }, Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("HybridSearchAsync", exception.Message, StringComparison.Ordinal);
        Assert.Contains("reciprocal rank fusion", exception.Message, StringComparison.Ordinal);
    }

    // Elasticsearch takes at most 10,000 candidates: the connector says so before the request.
    [Fact]
    public async Task SearchAsync_throws_for_top_and_Skip_above_10000()
    {
        var collection = await CreateCollectionAsync(nameof(SearchAsync_throws_for_top_and_Skip_above_10000));
        var hybrid = (IKeywordHybridSearchable<Record>)collection;

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 10_001, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 10, new() { Skip = 9_995 }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => hybrid.HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["foo"], top: 10_001, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
    }

    // top below 1 and a negative Skip throw before the request, as GetAsync with a filter and HybridSearchAsync do for top.
    [Fact]
    public async Task Searches_throw_for_top_below_1_and_negative_Skip()
    {
        var collection = await CreateCollectionAsync(nameof(Searches_throw_for_top_below_1_and_negative_Skip));
        var hybrid = (IKeywordHybridSearchable<Record>)collection;

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 0, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, new() { Skip = -1 }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => hybrid.HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["foo"], top: 1, new() { Skip = -1 }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.GetAsync(r => true, top: 1, new() { Skip = -1 }, Cancellation).ToListAsync(Cancellation).AsTask());
    }

    // The exception names the parameter that goes over the limit, and gives both values.
    [Fact]
    public async Task SearchAsync_names_the_parameter_above_10000()
    {
        var collection = await CreateCollectionAsync(nameof(SearchAsync_names_the_parameter_above_10000));

        var top = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 10_001, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        var skip = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 10, new() { Skip = 9_995 }, Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal("top", top.ParamName);
        Assert.Equal("options.Skip", skip.ParamName);
        Assert.Contains("10", skip.Message, StringComparison.Ordinal);
        Assert.Contains("9995", skip.Message, StringComparison.Ordinal);
    }

    // An index created with dot_product, as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did for DotProductSimilarity: the
    // score follows the similarity of the index, not the one the connector would create.
    [Fact]
    public async Task SearchAsync_scores_an_existing_dot_product_index()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(SearchAsync_scores_an_existing_dot_product_index));
        var client = ElasticsearchTestStore.Instance.Client;
        await client.Indices.DeleteAsync(name, r => r.IgnoreUnavailable(true), Cancellation);
        await client.Transport.RequestAsync<StringResponse>(
            Transport.HttpMethod.PUT,
            $"/{name}",
            PostData.String(/*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":true,"similarity":"dot_product","index_options":{"type":"flat"}}}}}"""), Cancellation);

        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(name);
        await collection.UpsertAsync(
        [
            new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } },
            new DotProductRecord { Key = "orthogonal", Vector = new float[] { 0, 1, 0, 0 } },
            new DotProductRecord { Key = "opposite", Vector = new float[] { -1, 0, 0, 0 } },
        ], Cancellation);
        await client.Indices.RefreshAsync(name, Cancellation);

        var results = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 3, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same", "orthogonal", "opposite"], results.Select(r => r.Record.Key));
        Assert.Equal([1d, 0d, -1d], results.Select(r => Math.Round(r.Score!.Value, 2)));
    }

    // An index whose similarity belongs to another family than the distance function of the property, as an index created by
    // hand or before the model changed can have: the scores cannot be the values of the function.
    [Theory]
    [InlineData("l2_norm", DistanceFunction.CosineSimilarity)]
    [InlineData("cosine", DistanceFunction.EuclideanDistance)]
    [InlineData("max_inner_product", DistanceFunction.CosineSimilarity)]
    [InlineData("max_inner_product", DistanceFunction.CosineDistance)]
    [InlineData("cosine", DistanceFunction.DotProductSimilarity)]
    [InlineData("cosine", DistanceFunction.NegativeDotProductSimilarity)]
    [InlineData("l2_norm", DistanceFunction.DotProductSimilarity)]
    public async Task SearchAsync_throws_for_an_index_similarity_the_distance_function_cannot_score(string similarity, string distanceFunction)
    {
        var collection = await CreateIndexAsync(similarity, distanceFunction);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains(similarity, exception.Message, StringComparison.Ordinal);
        Assert.Contains(distanceFunction, exception.Message, StringComparison.Ordinal);
    }

    // The pairs that score right, as Elasticsearch scores them: cosine and dot_product, whose vectors are unit-length, for the
    // cosine functions; dot_product and max_inner_product for the dot product functions.
    [Theory]
    [InlineData("dot_product", DistanceFunction.CosineSimilarity, 1d)]
    [InlineData("dot_product", DistanceFunction.CosineDistance, 0d)]
    [InlineData("dot_product", DistanceFunction.NegativeDotProductSimilarity, -1d)]
    [InlineData("max_inner_product", DistanceFunction.NegativeDotProductSimilarity, -1d)]
    public async Task SearchAsync_scores_an_index_similarity_the_distance_function_takes(string similarity, string distanceFunction, double score)
    {
        var collection = await CreateIndexAsync(similarity, distanceFunction);

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(score, Math.Round(result.Score!.Value, 2));
    }

    // A distance function Elasticsearch has no similarity for throws NotSupportedException also on an index that exists.
    [Fact]
    public async Task SearchAsync_throws_NotSupportedException_for_an_unsupported_distance_function_on_an_existing_index()
    {
        var collection = await CreateIndexAsync("cosine", DistanceFunction.ManhattanDistance);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
    }

    // An index created by hand with a similarity, and a dynamic collection on it with a distance function.
    private async Task<VectorStoreCollection<object, Dictionary<string, object?>>> CreateIndexAsync(string similarity, string distanceFunction)
    {
        var name = fixture.TestStore.AdjustCollectionName($"mismatch_{similarity}_{distanceFunction}");
        var client = ElasticsearchTestStore.Instance.Client;
        await client.Indices.DeleteAsync(name, r => r.IgnoreUnavailable(true), Cancellation);
        await client.Transport.RequestAsync<StringResponse>(
            Transport.HttpMethod.PUT,
            $"/{name}",
            PostData.String(/*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":true,"similarity":"SIMILARITY","index_options":{"type":"flat"}}}}}""".Replace("SIMILARITY", similarity, StringComparison.Ordinal)),
            Cancellation);

        VectorStoreCollectionDefinition definition = new()
        {
            Properties =
            [
                new VectorStoreKeyProperty("Key", typeof(string)),
                new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), 4) { DistanceFunction = distanceFunction, IndexKind = IndexKind.Flat }
            ]
        };
        var collection = fixture.TestStore.DefaultVectorStore.GetDynamicCollection(name, definition);
        await collection.UpsertAsync(
        [
            new Dictionary<string, object?> { ["Key"] = "same", ["Vector"] = new ReadOnlyMemory<float>([1, 0, 0, 0]) },
            new Dictionary<string, object?> { ["Key"] = "opposite", ["Vector"] = new ReadOnlyMemory<float>([-1, 0, 0, 0]) },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);
        return collection;
    }

    // The collection keeps the similarity it read from the mapping; EnsureCollectionExistsAsync reads it again, also when the index
    // already exists, as after another process recreated it with another similarity.
    [Fact]
    public async Task EnsureCollectionExistsAsync_reads_the_similarity_again()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(EnsureCollectionExistsAsync_reads_the_similarity_again));
        var client = ElasticsearchTestStore.Instance.Client;
        using var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(name);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);
        Assert.Equal(1d, Math.Round((await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation)).Score!.Value, 2));

        // Recreated by hand with dot_product, the similarity of 0.3.1.
        await client.Indices.DeleteAsync(name, Cancellation);
        await client.Transport.RequestAsync<StringResponse>(
            Transport.HttpMethod.PUT,
            $"/{name}",
            PostData.String(/*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":true,"similarity":"dot_product","index_options":{"type":"flat"}}}}}"""),
            Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
    }

    // EnsureCollectionDeletedAsync forgets the similarity also when the index is already gone, as after another process deleted it.
    [Fact]
    public async Task EnsureCollectionDeletedAsync_forgets_the_similarity_of_a_missing_index()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(EnsureCollectionDeletedAsync_forgets_the_similarity_of_a_missing_index));
        var client = ElasticsearchTestStore.Instance.Client;
        using var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(name);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);
        Assert.Equal(1d, Math.Round((await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation)).Score!.Value, 2));

        // Deleted by another process, so the collection gets a 404; then created again with dot_product, the similarity of 0.3.1.
        await client.Indices.DeleteAsync(name, Cancellation);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await client.Transport.RequestAsync<StringResponse>(
            Transport.HttpMethod.PUT,
            $"/{name}",
            PostData.String(/*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":true,"similarity":"dot_product","index_options":{"type":"flat"}}}}}"""),
            Cancellation);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
    }

    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync(string name)
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, Record>(fixture.TestStore.AdjustCollectionName(name));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);

        // The further the record, the lower its similarity to [1, 0, 0, 0].
        var records = Enumerable.Range(1, RecordCount).Select(i => new Record { Key = $"r{i}", Text = "foo", Vector = new float[] { 1, i / 10f, 0, 0 } }).ToList();
        await collection.UpsertAsync(records, Cancellation);

        // Not WaitForDataAsync: it waits for a search that returns every record, which is what the tests check.
        await ElasticsearchTestStore.Instance.Client.Indices.RefreshAsync(collection.Name, Cancellation);

        return collection;
    }

    public sealed class DotProductRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.DotProductSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsFullTextIndexed = true)]
        public string Text { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Hnsw)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
