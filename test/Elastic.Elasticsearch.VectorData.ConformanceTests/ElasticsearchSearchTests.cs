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

    // A keyword no record has, so the kNN part alone finds the records, and k and num_candidates decide how many.
    [Fact]
    public async Task HybridSearchAsync_returns_top_records_above_10()
    {
        var collection = await CreateCollectionAsync(nameof(HybridSearchAsync_returns_top_records_above_10));

        var results = await ((IKeywordHybridSearchable<Record>)collection).HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["bar"], top: RecordCount, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(RecordCount, results.Select(r => r.Record.Key).Distinct().Count());
    }

    [Fact]
    public async Task HybridSearchAsync_returns_top_records_after_Skip()
    {
        var collection = await CreateCollectionAsync(nameof(HybridSearchAsync_returns_top_records_after_Skip));

        var all = await ((IKeywordHybridSearchable<Record>)collection).HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["bar"], top: RecordCount, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var results = await ((IKeywordHybridSearchable<Record>)collection).HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["bar"], top: 10, new() { Skip = 5 }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal(10, results.Count);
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

    // The limit takes 10,000 itself: top of 10,000, or top and Skip that add up to it, search.
    [Fact]
    public async Task Searches_take_top_and_Skip_that_add_up_to_10000()
    {
        var collection = await CreateCollectionAsync(nameof(Searches_take_top_and_Skip_that_add_up_to_10000));
        var hybrid = (IKeywordHybridSearchable<Record>)collection;

        var all = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 10_000, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var skipped = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 10, new() { Skip = 9_990 }, Cancellation).ToListAsync(Cancellation);
        var hybridAll = await hybrid.HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["foo"], top: 10_000, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var hybridSkipped = await hybrid.HybridSearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), ["foo"], top: 10, new() { Skip = 9_990 }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal((RecordCount, 0), (all.Count, skipped.Count));
        Assert.Equal((RecordCount, 0), (hybridAll.Count, hybridSkipped.Count));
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
        Assert.Contains("top 10 + Skip 9995 is 10005", skip.Message, StringComparison.Ordinal);
    }

    // An argument the search cannot take throws before any request: before the read of the mapping, before the embedding generator,
    // which usually calls a service, and before the search.
    [Fact]
    public async Task Searches_check_the_arguments_before_any_request()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(Searches_check_the_arguments_before_any_request));
        var client = new CountingElasticsearchClient(ElasticsearchTestStore.Instance.Client);
        var generator = new CountingEmbeddingGenerator();
        using var collection = new ElasticsearchCollection<string, TextRecord>(() => client, name, new() { EmbeddingGenerator = generator });

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync("[1, 0, 0, 0]", top: 10_001, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync("[1, 0, 0, 0]", top: 10, new() { Skip = 9_995 }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync("[1, 0, 0, 0]", top: 0, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.SearchAsync("[1, 0, 0, 0]", top: 1, new() { Skip = -1 }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.HybridSearchAsync("[1, 0, 0, 0]", ["foo"], top: 0, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.HybridSearchAsync("[1, 0, 0, 0]", ["foo"], top: 1, new() { Skip = -1 }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.GetAsync(r => true, top: 0, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.GetAsync(r => true, top: 1, new() { Skip = -1 }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.SearchAsync("[1, 0, 0, 0]", top: 1, new() { Filter = r => r.Text.Contains("foo") }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(42, top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.HybridSearchAsync("[1, 0, 0, 0]", ["foo"], top: 10_001, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => collection.HybridSearchAsync("[1, 0, 0, 0]", ["foo"], top: 10, new() { Skip = 9_995 }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.HybridSearchAsync("[1, 0, 0, 0]", ["foo"], top: 1, new() { Filter = r => r.Text.Contains("foo") }, Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.HybridSearchAsync("[1, 0, 0, 0]", ["foo"], top: 1, new() { AdditionalProperty = r => r.Tag }, Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal((0, 0, 0), (generator.Calls, client.Reads, client.Searches));
    }

    // An index created with dot_product, as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did for DotProductSimilarity: the
    // score follows the similarity of the index, not the one the connector would create.
    [Fact]
    public async Task SearchAsync_scores_an_existing_dot_product_index()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(SearchAsync_scores_an_existing_dot_product_index));
        var client = ElasticsearchTestStore.Instance.Client;
        await ElasticsearchRequests.CreateIndexAsync(client, name, ElasticsearchRequests.DotProductIndex);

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

        // Quoted, as the message names them: the name of the index has them too.
        Assert.Contains($"'{similarity}'", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"'{distanceFunction}'", exception.Message, StringComparison.Ordinal);
    }

    // The pairs that score right, as Elasticsearch scores them: cosine and dot_product, whose vectors are unit-length, for the
    // cosine functions; dot_product and max_inner_product for the dot product functions. The same vector and the opposite one give
    // the two ends of each function, and a threshold between them keeps the same vector, in the direction of the function.
    [Theory]
    [InlineData("dot_product", DistanceFunction.CosineSimilarity, 1d, -1d, 0d)]
    [InlineData("dot_product", DistanceFunction.CosineDistance, 0d, 2d, 1d)]
    [InlineData("dot_product", DistanceFunction.DotProductSimilarity, 1d, -1d, 0d)]
    [InlineData("dot_product", DistanceFunction.NegativeDotProductSimilarity, -1d, 1d, 0d)]
    [InlineData("dot_product", "max_inner_product", 1d, -1d, 0d)]
    [InlineData("max_inner_product", DistanceFunction.DotProductSimilarity, 1d, -1d, 0d)]
    [InlineData("max_inner_product", DistanceFunction.NegativeDotProductSimilarity, -1d, 1d, 0d)]
    [InlineData("max_inner_product", "max_inner_product", 1d, -1d, 0d)]
    public async Task SearchAsync_scores_an_index_similarity_the_distance_function_takes(string similarity, string distanceFunction, double same, double opposite, double threshold)
    {
        var collection = await CreateIndexAsync(similarity, distanceFunction);

        var results = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var kept = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 2, new() { ScoreThreshold = threshold }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same", "opposite"], results.Select(r => r.Record["Key"]));
        Assert.Equal([same, opposite], results.Select(r => Math.Round(r.Score!.Value, 2)));
        Assert.Equal(["same"], kept.Select(r => r.Record["Key"]));
    }

    // A distance function Elasticsearch has no similarity for throws NotSupportedException also on an index that exists.
    [Fact]
    public async Task SearchAsync_throws_NotSupportedException_for_an_unsupported_distance_function_on_an_existing_index()
    {
        var collection = await CreateIndexAsync("cosine", DistanceFunction.ManhattanDistance);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
    }

    // A similarity the distance function cannot score, and a distance function Elasticsearch has no similarity for, fail every
    // search: the search throws before it generates the vector and before it searches.
    [Theory]
    [InlineData("l2_norm", DistanceFunction.CosineSimilarity, typeof(InvalidOperationException))]
    [InlineData("cosine", DistanceFunction.ManhattanDistance, typeof(NotSupportedException))]
    public async Task SearchAsync_checks_the_similarity_before_generating_the_vector_and_searching(string similarity, string distanceFunction, Type exception)
    {
        var name = (await CreateIndexAsync(similarity, distanceFunction)).Name;
        var client = new CountingElasticsearchClient(ElasticsearchTestStore.Instance.Client);
        var generator = new CountingEmbeddingGenerator();
        using var collection = new ElasticsearchCollection<string, TextRecord>(() => client, name, new()
        {
            EmbeddingGenerator = generator,
            Definition = new()
            {
                Properties =
                [
                    new VectorStoreKeyProperty(nameof(TextRecord.Key), typeof(string)),
                    new VectorStoreVectorProperty(nameof(TextRecord.Vector), typeof(string), 4) { DistanceFunction = distanceFunction, IndexKind = IndexKind.Flat }
                ]
            }
        });

        await Assert.ThrowsAsync(exception, () => collection.SearchAsync("[1, 0, 0, 0]", top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal((0, 0), (generator.Calls, client.Searches));
    }

    // A distance function Elasticsearch has no similarity for is an error of the model: it throws before any request, also on an
    // index that does not exist.
    [Fact]
    public async Task SearchAsync_throws_NotSupportedException_for_an_unsupported_distance_function_before_any_request()
    {
        var name = fixture.TestStore.AdjustCollectionName("unsupported_function_missing_index");
        await ElasticsearchRequests.SendAsync(ElasticsearchTestStore.Instance.Client, Transport.HttpMethod.DELETE, $"/{name}?ignore_unavailable=true");
        var client = new CountingElasticsearchClient(ElasticsearchTestStore.Instance.Client);
        using var collection = new ElasticsearchCollection<string, Record>(() => client, name, new()
        {
            Definition = new()
            {
                Properties =
                [
                    new VectorStoreKeyProperty(nameof(Record.Key), typeof(string)),
                    new VectorStoreVectorProperty(nameof(Record.Vector), typeof(ReadOnlyMemory<float>), 4) { DistanceFunction = DistanceFunction.ManhattanDistance }
                ]
            }
        });

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal((0, 0), (client.Reads, client.Searches));
    }

    // An index created by hand with a similarity, and a dynamic collection on it with a distance function.
    private async Task<VectorStoreCollection<object, Dictionary<string, object?>>> CreateIndexAsync(string similarity, string distanceFunction)
    {
        var name = fixture.TestStore.AdjustCollectionName($"mismatch_{similarity}_{distanceFunction}");
        await ElasticsearchRequests.CreateIndexAsync(ElasticsearchTestStore.Instance.Client, name, ElasticsearchRequests.VectorIndex(similarity));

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
        await ElasticsearchRequests.CreateIndexAsync(client, name, ElasticsearchRequests.DotProductIndex);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
    }

    // An index whose mapping has no vector field yet, as one created before its documents: the first search finds nothing. Then the
    // field comes with dot_product, the similarity of 0.3.1, and the search scores by it.
    [Fact]
    public async Task SearchAsync_reads_the_mapping_again_when_it_had_no_vector_field()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(SearchAsync_reads_the_mapping_again_when_it_had_no_vector_field));
        var client = ElasticsearchTestStore.Instance.Client;
        await ElasticsearchRequests.CreateIndexAsync(client, name, TextIndex);
        using var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(name);

        Assert.Empty(await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation));

        // The field, as the mapping of an index of 0.3.1 has it.
        var field = System.Text.Json.Nodes.JsonNode.Parse(ElasticsearchRequests.DotProductIndex)!["mappings"]!.ToJsonString();
        await ElasticsearchRequests.SendAsync(client, Transport.HttpMethod.PUT, $"/{name}/_mapping", field);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
    }

    // The field created at the first document by the dynamic mapping of Elasticsearch, with cosine: a distance function that cannot
    // score cosine throws, as on an index that had the field from the start.
    [Theory]
    [InlineData(DistanceFunction.DotProductSimilarity)]
    [InlineData(DistanceFunction.EuclideanDistance)]
    public async Task SearchAsync_reads_the_mapping_again_when_the_dynamic_mapping_creates_the_vector_field(string distanceFunction)
    {
        var name = fixture.TestStore.AdjustCollectionName($"dynamic_vector_{distanceFunction}");
        await ElasticsearchRequests.CreateIndexAsync(ElasticsearchTestStore.Instance.Client, name, TextIndex);

        // Elasticsearch maps an array of 128 to 4096 numbers as a dense_vector with cosine, and a shorter one as float.
        var vector = new ReadOnlyMemory<float>([1, .. new float[127]]);
        VectorStoreCollectionDefinition definition = new()
        {
            Properties =
            [
                new VectorStoreKeyProperty("Key", typeof(string)),
                new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), 128) { DistanceFunction = distanceFunction }
            ]
        };
        using var collection = fixture.TestStore.DefaultVectorStore.GetDynamicCollection(name, definition);

        Assert.Empty(await collection.SearchAsync(vector, top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation));

        await collection.UpsertAsync(new Dictionary<string, object?> { ["Key"] = "same", ["Vector"] = vector }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(vector, top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("'cosine'", exception.Message, StringComparison.Ordinal);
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
        await ElasticsearchRequests.SendAsync(client, Transport.HttpMethod.DELETE, $"/{name}");
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await ElasticsearchRequests.SendAsync(client, Transport.HttpMethod.PUT, $"/{name}", ElasticsearchRequests.DotProductIndex);
        await collection.UpsertAsync(new DotProductRecord { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
    }

    // An index without a vector field, as one created before its documents.
    private const string TextIndex = /*lang=json,strict*/ """{"mappings":{"properties":{"text":{"type":"text"}}}}""";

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

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsFullTextIndexed = true)]
        public string Text { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Hnsw)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    // A record whose vector the embedding generator makes from a text.
    public sealed class TextRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsFullTextIndexed = true)]
        public string Text { get; set; } = "";

        [VectorStoreData]
        public string Tag { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Flat)]
        public string? Vector { get; set; }
    }
}
