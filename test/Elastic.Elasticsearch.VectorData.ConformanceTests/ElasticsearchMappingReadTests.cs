// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Text.Json.Serialization;

using Elastic.Clients.Elasticsearch;
using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;
using Elastic.Transport;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// The read of the mapping: only the fields a search or a filter needs, from the JSON of the response, in every index the name of
// the collection resolves to. The collection object keeps what it read until EnsureCollectionExistsAsync or
// EnsureCollectionDeletedAsync.
public class ElasticsearchMappingReadTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static ElasticsearchClient Client => ElasticsearchTestStore.Instance.Client;

    // Every distance function on an index the connector creates: the value of the function, and a threshold that keeps the record
    // on the better side of it.
    [Theory]
    [InlineData(DistanceFunction.CosineSimilarity, 1d, 0.6d, 0.8d)]
    [InlineData(DistanceFunction.CosineDistance, 0d, 0.4d, 0.2d)]
    [InlineData(DistanceFunction.DotProductSimilarity, 1d, 0.6d, 0.8d)]
    [InlineData(DistanceFunction.NegativeDotProductSimilarity, -1d, -0.6d, -0.8d)]
    [InlineData(MaxInnerProduct, 1d, 0.6d, 0.8d)]
    [InlineData(DistanceFunction.EuclideanDistance, 0d, 0.89d, 0.5d)]
    [InlineData(DistanceFunction.EuclideanSquaredDistance, 0d, 0.8d, 0.5d)]
    public async Task Every_distance_function_scores_an_index_the_connector_creates(string distanceFunction, double same, double other, double threshold)
    {
        var collection = await CreateCollectionAsync($"function_{distanceFunction}", distanceFunction, IndexKind.Flat, dimensions: 4);

        var results = await collection.SearchAsync(Vector(4, 1, 0), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var kept = await collection.SearchAsync(Vector(4, 1, 0), top: 2, new() { ScoreThreshold = threshold }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same", "other"], results.Select(r => r.Record["Key"]));
        Assert.Equal([same, other], results.Select(r => Math.Round(r.Score!.Value, 2)));
        Assert.Equal(["same"], kept.Select(r => r.Record["Key"]));
    }

    // The index kinds that quantize the vectors: the read takes the similarity whatever the index options, and the scores are
    // close to the exact ones. bbq takes 64 dimensions or more, and int4 an even number. The vectors are dense, since int4 ranks
    // vectors of mostly zeros wrong. A refresh of Elasticsearch can come between the two records and put each in a segment of
    // its own, which quantizes it alone: the test writes them so too.
    [Theory]
    [InlineData("int8_hnsw", false)]
    [InlineData("int4_hnsw", false)]
    [InlineData("bbq_hnsw", false)]
    [InlineData("int8_flat", false)]
    [InlineData("int4_flat", false)]
    [InlineData("bbq_flat", false)]
    [InlineData("int8_hnsw", true)]
    [InlineData("int4_hnsw", true)]
    [InlineData("bbq_hnsw", true)]
    [InlineData("int8_flat", true)]
    [InlineData("int4_flat", true)]
    [InlineData("bbq_flat", true)]
    public async Task The_index_kinds_that_quantize_score_by_the_distance_function(string indexKind, bool twoSegments)
    {
        var collection = await CreateCollectionAsync($"kind_{indexKind}", DistanceFunction.CosineSimilarity, indexKind, dimensions: 64, twoSegments);

        var results = await collection.SearchAsync(DenseVector(64, 1, 0), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same", "other"], results.Select(r => r.Record["Key"]));
        Assert.InRange(results[0].Score!.Value, 0.9, 1.1);
        Assert.InRange(results[1].Score!.Value, 0.5, 0.7);
    }

    // A short array of numbers comes from the dynamic mapping as float, not as a vector field: the search fails in Elasticsearch,
    // as with Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_float_field_from_the_dynamic_mapping_fails_the_search_in_Elasticsearch(bool compatibility)
    {
        var name = fixture.TestStore.AdjustCollectionName($"dynamic_float_{compatibility}");
        await ElasticsearchRequests.CreateIndexAsync(Client, name, ElasticsearchRequests.TextIndex);
        await ElasticsearchRequests.WriteDocumentAsync(Client, name, "same");
        var collection = ElasticsearchTestStore.Instance.GetVectorStore(new() { SemanticKernelConnectorCompatibility = compatibility })
            .GetDynamicCollection(name, Definition(DistanceFunction.CosineSimilarity, IndexKind.Flat, dimensions: 4));

        var exception = await Assert.ThrowsAsync<VectorStoreException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal(400, (exception.InnerException as TransportException)?.ApiCallDetails?.HttpStatusCode);
    }

    // Values that the client 8.19.12 cannot deserialize: index options and an element type of Elasticsearch 9, as Elasticsearch
    // 9.3.3 writes them, and a type of a plugin on another field. The read asks for the vector field only, and takes its type, its
    // similarity and its element type.
    [Theory]
    [InlineData("bbq_disk", BbqDiskVector, null)]
    [InlineData("bfloat16", Bfloat16Vector, null)]
    [InlineData("annotated_text", FlatVector, AnnotatedTextField)]
    public async Task A_value_the_client_does_not_know_does_not_fail_the_search(string value, string vector, string? notes)
    {
        var name = await CreateIndexAsync($"unknown_{value}", "cosine", ("same", [1, 0, 0, 0]));
        var client = new CannedMappingClient(Client, vector, notes);
        using var collection = new ElasticsearchDynamicCollection(() => client, name, new() { Definition = Definition(DistanceFunction.CosineSimilarity, IndexKind.Flat, dimensions: 4) });

        var result = await collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
        Assert.Equal(["vector"], client.Fields);
    }

    // Vectors of byte elements, which take whole numbers: cosine, l2_norm and max_inner_product score as for float. Elasticsearch
    // 8.19.26 gives 0.8215879, 0.03846154 and 23 for these vectors, whose cosine is 0.64, squared distance 25 and dot product 22.
    [Theory]
    [InlineData("cosine", DistanceFunction.CosineSimilarity, 0.64d)]
    [InlineData("l2_norm", DistanceFunction.EuclideanSquaredDistance, 25d)]
    [InlineData("max_inner_product", DistanceFunction.DotProductSimilarity, 22d)]
    public async Task Byte_vectors_score_where_the_formula_is_the_one_of_float(string similarity, string distanceFunction, double score)
    {
        var collection = await CreateElementIndexAsync($"byte_{similarity}", "byte", 4, similarity, distanceFunction);

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([3, -2, 1, 5]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(score, Math.Round(result.Score!.Value, 2));
    }

    // Elasticsearch scores byte vectors with dot_product as 0.5 + dot product / (32768 * dimensions), whose float loses up to 2 of
    // the dot product at 1024 dimensions: the search throws, where the formula of float would give 0.0003 for a dot product of 22.
    [Fact]
    public async Task Byte_vectors_with_dot_product_throw_InvalidOperationException()
    {
        var collection = await CreateElementIndexAsync("byte_dot_product", "byte", 4, "dot_product", DistanceFunction.DotProductSimilarity);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([3, -2, 1, 5]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("'byte'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'dot_product'", exception.Message, StringComparison.Ordinal);
    }

    // Elasticsearch scores bit vectors, which take only l2_norm, by their Hamming distance: (bits - distance) / bits. No distance
    // function gives that value, so the search throws.
    [Fact]
    public async Task Bit_vectors_throw_InvalidOperationException()
    {
        var collection = await CreateElementIndexAsync("bit_l2_norm", "bit", 32, "l2_norm", DistanceFunction.EuclideanDistance);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 2, 3, 5]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("'bit'", exception.Message, StringComparison.Ordinal);
    }

    // An element type the connector does not know cannot be scored either.
    [Fact]
    public async Task An_element_type_the_connector_does_not_know_throws_InvalidOperationException()
    {
        var name = await CreateIndexAsync("unknown_element_type", "cosine", ("same", [1, 0, 0, 0]));
        var client = new CannedMappingClient(Client, Bfloat16Vector.Fill("bfloat16", "int2"), null);
        using var collection = new ElasticsearchDynamicCollection(() => client, name, new() { Definition = Definition(DistanceFunction.CosineSimilarity, IndexKind.Flat, dimensions: 4) });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("'int2'", exception.Message, StringComparison.Ordinal);
    }

    // A similarity the connector does not know cannot be scored: the search says which one.
    [Fact]
    public async Task A_similarity_the_connector_does_not_know_throws_InvalidOperationException()
    {
        var name = await CreateIndexAsync("unknown_similarity", "cosine", ("same", [1, 0, 0, 0]));
        var client = new CannedMappingClient(Client, FlatVector.Fill("cosine", "hamming"), null);
        using var collection = new ElasticsearchDynamicCollection(() => client, name, new() { Definition = Definition(DistanceFunction.CosineSimilarity, IndexKind.Flat, dimensions: 4) });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("'hamming'", exception.Message, StringComparison.Ordinal);
    }

    // Names with a dot, which Elasticsearch turns into objects: the read takes the fields by their full names. The index has
    // dot_product, as 0.3.1 created it, so the similarity this version creates would score wrong.
    [Fact]
    public async Task Names_with_a_dot_read_the_fields_inside_the_objects()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(Names_with_a_dot_read_the_fields_inside_the_objects));
        await ElasticsearchRequests.CreateIndexAsync(Client, name, /*lang=json,strict*/ """{"mappings":{"properties":{"emb":{"properties":{"v":{"type":"dense_vector","dims":4,"similarity":"dot_product","index_options":{"type":"flat"}}}},"meta":{"properties":{"price":{"type":"double"}}}}}}""");
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DottedRecord>(name);
        await collection.UpsertAsync(
        [
            new DottedRecord { Key = "same", Price = 8.5m, Vector = new float[] { 1, 0, 0, 0 } },
            new DottedRecord { Key = "other", Price = 10m, Vector = new float[] { 0.6f, 0.8f, 0, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var results = await collection.SearchAsync(Vector(4, 1, 0), top: 2, new() { Filter = r => r.Price > 5m }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same", "other"], results.Select(r => r.Record.Key));
        Assert.Equal([1d, 0.6d], results.Select(r => Math.Round(r.Score!.Value, 2)));
    }

    // A comma in a name, which the read of field mappings splits as a list: a wildcard stands for it, and the read takes the field
    // whose full name is the name, not the others the wildcard finds.
    [Fact]
    public async Task A_name_with_a_comma_reads_its_own_field()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_name_with_a_comma_reads_its_own_field));
        await ElasticsearchRequests.CreateIndexAsync(Client, name, /*lang=json,strict*/ """{"mappings":{"properties":{"price,eur":{"type":"double"},"price_eur":{"type":"keyword"},"price":{"type":"keyword"}}}}""");
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, CommaRecord>(name);
        await collection.UpsertAsync(
        [
            new CommaRecord { Key = "two_digits", Price = 8.50m, Vector = new float[] { 1, 0, 0, 0 } },
            new CommaRecord { Key = "ten", Price = 10m, Vector = new float[] { 0, 1, 0, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var results = await collection.GetAsync(r => r.Price > 9.5m, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["ten"], results.Select(r => r.Key));
    }

    // An alias over indices with different similarities: the hits of one index would score by the formula of the other, so the
    // search throws and names them.
    [Fact]
    public async Task An_alias_over_indices_with_different_similarities_throws()
    {
        var alias = fixture.TestStore.AdjustCollectionName(nameof(An_alias_over_indices_with_different_similarities_throws));
        await CreateIndexAsync($"{alias}_a", "dot_product", ("same", [1, 0, 0, 0]), alias);
        await CreateIndexAsync($"{alias}_b", "max_inner_product", ("other", [0.6f, 0.8f, 0, 0]), alias);
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(alias);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("'dot_product'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'max_inner_product'", exception.Message, StringComparison.Ordinal);
    }

    // An alias over indices with the same similarity scores the hits of all of them.
    [Fact]
    public async Task An_alias_over_indices_with_the_same_similarity_scores()
    {
        var alias = fixture.TestStore.AdjustCollectionName(nameof(An_alias_over_indices_with_the_same_similarity_scores));
        await CreateIndexAsync($"{alias}_a", "dot_product", ("same", [1, 0, 0, 0]), alias);
        await CreateIndexAsync($"{alias}_b", "dot_product", ("other", [0.6f, 0.8f, 0, 0]), alias);
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(alias);

        var results = await collection.SearchAsync(Vector(4, 1, 0), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same", "other"], results.Select(r => r.Record.Key));
        Assert.Equal([1d, 0.6d], results.Select(r => Math.Round(r.Score!.Value, 2)));
    }

    // An index of the alias without the vector field gives no hits. Then the field comes into it with another similarity: the
    // collection did not keep a read that lacked the field, so the next search reads again and throws.
    [Fact]
    public async Task An_index_of_the_alias_whose_field_comes_later_is_read_again()
    {
        var alias = fixture.TestStore.AdjustCollectionName(nameof(An_index_of_the_alias_whose_field_comes_later_is_read_again));
        await CreateIndexAsync($"{alias}_a", "dot_product", ("same", [1, 0, 0, 0]), alias);
        await ElasticsearchRequests.CreateIndexAsync(Client, $"{alias}_b", ElasticsearchRequests.TextIndex);
        await ElasticsearchRequests.SendAsync(Client, HttpMethod.PUT, $"/{alias}_b/_alias/{alias}");
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(alias);

        var first = await collection.SearchAsync(Vector(4, 1, 0), top: 2, cancellationToken: Cancellation).SingleAsync(Cancellation);
        await ElasticsearchRequests.SendAsync(Client, HttpMethod.PUT, $"/{alias}_b/_mapping", VectorField("max_inner_product"));
        await ElasticsearchRequests.WriteDocumentAsync(Client, $"{alias}_b", "other", /*lang=json,strict*/ """{"vector":[0.6,0.8,0,0]}""");

        Assert.Equal(1d, Math.Round(first.Score!.Value, 2));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
    }

    // An index that comes into the alias after the collection kept the read: its hits come from an index the read did not cover,
    // so the search reads again, and throws for the other similarity.
    [Fact]
    public async Task An_index_that_comes_into_the_alias_is_read_after_its_hits()
    {
        var alias = fixture.TestStore.AdjustCollectionName(nameof(An_index_that_comes_into_the_alias_is_read_after_its_hits));
        await CreateIndexAsync($"{alias}_a", "dot_product", ("same", [1, 0, 0, 0]), alias);
        await ElasticsearchRequests.SendAsync(Client, HttpMethod.DELETE, $"/{alias}_b?ignore_unavailable=true");
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(alias);

        var first = await collection.SearchAsync(Vector(4, 1, 0), top: 2, cancellationToken: Cancellation).SingleAsync(Cancellation);
        await CreateIndexAsync($"{alias}_b", "max_inner_product", ("other", [0.6f, 0.8f, 0, 0]), alias);

        Assert.Equal(1d, Math.Round(first.Score!.Value, 2));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
    }

    // An alias over a double and a keyword decimal field: the keyword one would compare text, so the filter throws.
    [Fact]
    public async Task An_alias_over_a_double_and_a_keyword_decimal_throws_NotSupportedException()
    {
        var alias = fixture.TestStore.AdjustCollectionName(nameof(An_alias_over_a_double_and_a_keyword_decimal_throws_NotSupportedException));
        foreach (var (index, type, price) in new[] { ("a", "double", "8.5"), ("b", "keyword", "10.0") })
        {
            await ElasticsearchRequests.CreateIndexAsync(Client, $"{alias}_{index}", /*lang=json,strict*/ """{"mappings":{"properties":{"price":{"type":"TYPE"}}}}""".Fill("TYPE", type));
            await ElasticsearchRequests.WriteDocumentAsync(Client, $"{alias}_{index}", index, "{\"price\":" + price + "}");
            await ElasticsearchRequests.SendAsync(Client, HttpMethod.PUT, $"/{alias}_{index}/_alias/{alias}");
        }

        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, PriceRecord>(alias);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Price > 9.5m, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains($"'{alias}_b'", exception.Message, StringComparison.Ordinal);
    }

    // An index that does not exist: the read fails with the 404 of Elasticsearch, and keeps nothing, so the search after the index
    // is created reads it.
    [Fact]
    public async Task A_missing_index_fails_the_read_and_is_read_after_it_is_created()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_missing_index_fails_the_read_and_is_read_after_it_is_created));
        await ElasticsearchRequests.SendAsync(Client, HttpMethod.DELETE, $"/{name}?ignore_unavailable=true");
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(name);

        var exception = await Assert.ThrowsAsync<VectorStoreException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal("indices.get_field_mapping", exception.OperationName);
        Assert.Equal(404, (exception.InnerException as TransportException)?.ApiCallDetails?.HttpStatusCode);

        // HybridSearchAsync and GetAsync read the mapping for a decimal only, and fail the same way.
        using (var decimals = fixture.TestStore.DefaultVectorStore.GetCollection<string, TextRecord>(name))
        {
            foreach (var operation in new Func<Task>[]
            {
                () => decimals.GetAsync(r => r.Price == 8.5m, top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask(),
                () => ((IKeywordHybridSearchable<TextRecord>)decimals).HybridSearchAsync(Vector(4, 1, 0), ["foo"], top: 1, new() { Filter = r => r.Price == 8.5m }, Cancellation).ToListAsync(Cancellation).AsTask(),
            })
            {
                var failed = await Assert.ThrowsAsync<VectorStoreException>(operation);

                Assert.Equal("indices.get_field_mapping", failed.OperationName);
                Assert.Equal(404, (failed.InnerException as TransportException)?.ApiCallDetails?.HttpStatusCode);
            }
        }

        await CreateIndexAsync(name, "dot_product", ("same", [1, 0, 0, 0]));

        var result = await collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
    }

    // Hits from an index whose read has no vector field, at the read before the search and at the one after its hits: the
    // similarity that scores them is unknown, so the search throws instead of guessing it.
    [Fact]
    public async Task Hits_from_an_index_whose_read_has_no_vector_field_throw()
    {
        var name = await CreateIndexAsync(nameof(Hits_from_an_index_whose_read_has_no_vector_field_throw), "dot_product", ("same", [1, 0, 0, 0]));
        var client = new FieldLessClient(Client);
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal(2, client.Reads);
    }

    // A search cancelled during its read: the read stops with it and keeps nothing, so the next search reads.
    [Fact]
    public async Task A_cancelled_read_keeps_nothing_and_the_next_search_reads()
    {
        var name = await CreateIndexAsync(nameof(A_cancelled_read_keeps_nothing_and_the_next_search_reads), "dot_product", ("same", [1, 0, 0, 0]));
        var client = new GatedClient(Client, readFirst: false);
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);

        using (var cancellation = new CancellationTokenSource())
        {
            var cancelled = collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: cancellation.Token).ToListAsync(Cancellation).AsTask();
            await client.WaitForReadsAsync(1);
            cancellation.CancelAfter(TimeSpan.Zero);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        }

        client.Open();
        var result = await collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
        Assert.Equal(2, client.Reads);
    }

    // Two searches at once, and one is cancelled during its read: the other reads and scores on its own.
    [Fact]
    public async Task A_cancelled_search_does_not_stop_the_read_of_another_search()
    {
        var name = await CreateIndexAsync(nameof(A_cancelled_search_does_not_stop_the_read_of_another_search), "dot_product", ("same", [1, 0, 0, 0]));
        var client = new GatedClient(Client, readFirst: false);
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);
        using var cancellation = new CancellationTokenSource();

        var cancelled = collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: cancellation.Token).ToListAsync(Cancellation).AsTask();
        var other = collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation).AsTask();
        await client.WaitForReadsAsync(2);
        cancellation.CancelAfter(TimeSpan.Zero);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        client.Open();

        Assert.Equal(1d, Math.Round((await other).Score!.Value, 2));
        Assert.Equal(2, client.Reads);
    }

    // A search that reads the mapping before EnsureCollectionDeletedAsync or EnsureCollectionExistsAsync, while another process
    // recreates the index with max_inner_product: the read is of the old index, with dot_product, so the search reads again after
    // its hits, and scores by the new similarity. The old one would give 2.2 for a dot product of 0.6.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_search_that_EnsureCollection_overtakes_reads_the_mapping_again(bool deleted)
    {
        var name = await CreateIndexAsync($"overtaken_{deleted}", "dot_product", ("other", [0.6f, 0.8f, 0, 0]));
        var client = new GatedClient(Client, readFirst: true);
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);

        var search = collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation).AsTask();
        await client.WaitForReadsAsync(1);
        if (deleted)
        {
            await collection.EnsureCollectionDeletedAsync(Cancellation);
            await CreateIndexAsync(name, "max_inner_product", ("other", [0.6f, 0.8f, 0, 0]));
        }
        else
        {
            await CreateIndexAsync(name, "max_inner_product", ("other", [0.6f, 0.8f, 0, 0]));
            await collection.EnsureCollectionExistsAsync(Cancellation);
        }

        client.Open();

        Assert.Equal(0.6d, Math.Round((await search).Score!.Value, 2));
    }

    // The read belongs to the collection object: a new one, from GetCollection, reads the mapping of an index that another process
    // recreated with another similarity.
    [Fact]
    public async Task A_new_collection_object_reads_the_mapping_again()
    {
        var name = await CreateIndexAsync(nameof(A_new_collection_object_reads_the_mapping_again), "dot_product", ("other", [0.6f, 0.8f, 0, 0]));
        var first = await fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(name)
            .SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        await CreateIndexAsync(name, "max_inner_product", ("other", [0.6f, 0.8f, 0, 0]));
        var second = await fixture.TestStore.DefaultVectorStore.GetCollection<string, DotProductRecord>(name)
            .SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(0.6d, Math.Round(first.Score!.Value, 2));
        Assert.Equal(0.6d, Math.Round(second.Score!.Value, 2));
    }

    // With SemanticKernelConnectorCompatibility nothing reads the mapping, as in 0.3.1; a comparison on a decimal throws before
    // any request.
    [Fact]
    public async Task Compatibility_reads_no_mapping()
    {
        var name = await CreateIndexAsync(nameof(Compatibility_reads_no_mapping), "dot_product", ("same", [1, 0, 0, 0]));
        var client = new CountingElasticsearchClient(Client);
        using var collection = new ElasticsearchCollection<string, TextRecord>(() => client, name, new() { SemanticKernelConnectorCompatibility = true });

        await collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation);
        await collection.HybridSearchAsync(Vector(4, 1, 0), ["foo"], top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation);
        await collection.GetAsync(r => r.Text == "foo", top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation);
        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Price == 8.5m, top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal(0, client.Reads);
    }

    // A decimal property whose field the index lacks, or maps as float or long, as the dynamic mapping does for a number: a filter
    // cannot compare it as a double, so GetAsync, SearchAsync and HybridSearchAsync throw before they search.
    [Theory]
    [InlineData("missing", null, "no field")]
    [InlineData("float", "8.5", "float")]
    [InlineData("long", "10", "long")]
    public async Task A_decimal_field_that_is_not_a_double_throws_NotSupportedException(string field, string? price, string type)
    {
        var name = fixture.TestStore.AdjustCollectionName($"decimal_as_{field}");
        await ElasticsearchRequests.CreateIndexAsync(Client, name, ElasticsearchRequests.TextIndex);
        if (price is not null)
        {
            await ElasticsearchRequests.WriteDocumentAsync(Client, name, "same", "{\"price\":" + price + "}");
        }

        var client = new CountingElasticsearchClient(Client);
        using var collection = new ElasticsearchCollection<string, TextRecord>(() => client, name);
        var operations = new Func<Task>[]
        {
            () => collection.GetAsync(r => r.Price > 5m, top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask(),
            () => collection.SearchAsync(Vector(4, 1, 0), top: 1, new() { Filter = r => r.Price > 5m }, Cancellation).ToListAsync(Cancellation).AsTask(),
            () => collection.HybridSearchAsync(Vector(4, 1, 0), ["foo"], top: 1, new() { Filter = r => r.Price > 5m }, Cancellation).ToListAsync(Cancellation).AsTask(),
        };

        foreach (var operation in operations)
        {
            var exception = await Assert.ThrowsAsync<NotSupportedException>(operation);

            Assert.Contains($"as {type} instead of double", exception.Message, StringComparison.Ordinal);
        }

        Assert.Equal(0, client.Searches);
    }

    // A comparison with null and an ordering on a decimal read no mapping: the first compares no value, and the second follows the
    // index, as in 0.3.1.
    [Fact]
    public async Task A_comparison_with_null_and_an_ordering_read_no_mapping()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_comparison_with_null_and_an_ordering_read_no_mapping));
        var client = new CountingElasticsearchClient(Client);
        using var collection = new ElasticsearchCollection<string, TextRecord>(() => client, name);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(
        [
            new TextRecord { Key = "ten", Text = "foo", Price = 10m, Vector = new float[] { 1, 0, 0, 0 } },
            new TextRecord { Key = "two_digits", Text = "foo", Price = 8.50m, Discount = 1m, Vector = new float[] { 0, 1, 0, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var withoutDiscount = await collection.GetAsync(r => r.Discount == null, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var ordered = await collection.GetAsync(r => r.Text == "foo", top: 10, new() { OrderBy = o => o.Ascending(r => r.Price) }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["ten"], withoutDiscount.Select(r => r.Key));
        Assert.Equal(["two_digits", "ten"], ordered.Select(r => r.Key));
        Assert.Equal(0, client.Reads);
    }

    // HybridSearchAsync scores by reciprocal rank fusion, so it reads the mapping only for a comparison on a decimal.
    [Fact]
    public async Task HybridSearchAsync_reads_the_mapping_for_a_decimal_only()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(HybridSearchAsync_reads_the_mapping_for_a_decimal_only));
        var client = new CountingElasticsearchClient(Client);
        using var collection = new ElasticsearchCollection<string, TextRecord>(() => client, name);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new TextRecord { Key = "same", Text = "foo", Price = 8.5m, Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var all = await collection.HybridSearchAsync(Vector(4, 1, 0), ["foo"], top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation);
        var reads = client.Reads;
        var filtered = await collection.HybridSearchAsync(Vector(4, 1, 0), ["foo"], top: 1, new() { Filter = r => r.Price == 8.5m }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal((1, 1), (all.Count, filtered.Count));
        Assert.Equal((0, 1), (reads, client.Reads));
    }

    // A name with a colon is an index on a remote cluster, whose mapping the read cannot get: Elasticsearch answers 400 for a remote
    // index. So the collection does not read, and throws without the option, which names it; with the option the search returns
    // the _score, as in 0.3.1. The cluster of the tests is a remote cluster of itself.
    [Fact]
    public async Task A_remote_index_reads_no_mapping_and_throws_without_the_option()
    {
        var index = await CreateIndexAsync(nameof(A_remote_index_reads_no_mapping_and_throws_without_the_option), "dot_product", ("same", [1, 0, 0, 0]));
        await ElasticsearchRequests.SendAsync(Client, HttpMethod.PUT, "/_cluster/settings", /*lang=json,strict*/ """{"persistent":{"cluster.remote.self.seeds":["127.0.0.1:9300"]}}""");
        try
        {
            await SearchTheRemoteIndexAsync(index);
        }
        finally
        {
            await ElasticsearchRequests.SendAsync(Client, HttpMethod.PUT, "/_cluster/settings", /*lang=json,strict*/ """{"persistent":{"cluster.remote.self.seeds":null}}""");
        }
    }

    private static async Task SearchTheRemoteIndexAsync(string index)
    {
        var connected = false;
        for (var waited = 0; !connected && waited < 10000; waited += 100)
        {
            connected = (await ElasticsearchRequests.SendAsync(Client, HttpMethod.GET, "/_remote/info")).Contains("\"connected\":true", StringComparison.Ordinal);
            if (!connected)
            {
                await Task.Delay(100, Cancellation);
            }
        }

        Assert.True(connected);

        var client = new CountingElasticsearchClient(Client);
        using var collection = new ElasticsearchCollection<string, TextRecord>(() => client, $"self:{index}");
        using var compatible = new ElasticsearchCollection<string, TextRecord>(() => client, $"self:{index}", new() { SemanticKernelConnectorCompatibility = true });

        var search = await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        var filter = await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Price == 8.5m, top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        // A search that compares a decimal throws for the distance function first, as a search without the filter does.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 1, new() { Filter = r => r.Price == 8.5m }, Cancellation).ToListAsync(Cancellation).AsTask());
        var searches = client.Searches;
        var result = await compatible.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Contains("remote cluster", search.Message, StringComparison.Ordinal);
        Assert.Contains("SemanticKernelConnectorCompatibility", search.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("view_index_metadata", search.Message, StringComparison.Ordinal);
        Assert.Contains("remote cluster", filter.Message, StringComparison.Ordinal);
        Assert.Equal((0, 0), (client.Reads, searches));
        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
    }

    // A vector field with index false has no similarity, and a kNN search on it fails in Elasticsearch: the collection does not take
    // it for a vector field with the similarity cosine, so the search goes to Elasticsearch, as on a float field.
    [Fact]
    public async Task A_vector_field_that_is_not_indexed_fails_the_search_in_Elasticsearch()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_vector_field_that_is_not_indexed_fails_the_search_in_Elasticsearch));
        await ElasticsearchRequests.CreateIndexAsync(Client, name, /*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":false}}}}""");
        await ElasticsearchRequests.WriteDocumentAsync(Client, name, "same");
        using var collection = fixture.TestStore.DefaultVectorStore.GetDynamicCollection(name, Definition(DistanceFunction.EuclideanDistance, IndexKind.Flat, dimensions: 4));

        var exception = await Assert.ThrowsAsync<VectorStoreException>(
            () => collection.SearchAsync(Vector(4, 1, 0), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal(400, (exception.InnerException as TransportException)?.ApiCallDetails?.HttpStatusCode);
    }

    // The colon of a remote name comes before the name of the index; a colon inside a date math name, which starts with <, belongs
    // to the time zone of a local name.
    [Theory]
    [InlineData("index", false)]
    [InlineData("<logs-{now/d{yyyy.MM.dd|+12:00}}>", false)]
    [InlineData("self:index", true)]
    [InlineData("index,self:index", true)]
    [InlineData("self:<logs-{now/d}>", true)]
    public void A_remote_name_has_a_colon_before_the_name_of_the_index(string name, bool remote)
        => Assert.Equal(remote, ElasticsearchCollection<string, TextRecord>.IsRemoteName(name));

    // A read that succeeds stays with the collection: two searches and two filters on a decimal read the mapping once.
    [Fact]
    public async Task A_read_that_succeeds_is_kept()
    {
        var name = fixture.TestStore.AdjustCollectionName(nameof(A_read_that_succeeds_is_kept));
        var client = new CountingElasticsearchClient(Client);
        using var collection = new ElasticsearchCollection<string, TextRecord>(() => client, name);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new TextRecord { Key = "same", Text = "foo", Price = 8.5m, Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        for (var i = 0; i < 2; i++)
        {
            Assert.Single(await collection.SearchAsync(Vector(4, 1, 0), top: 1, new() { Filter = r => r.Price == 8.5m }, Cancellation).ToListAsync(Cancellation));
            Assert.Single(await collection.GetAsync(r => r.Price == 8.5m, top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation));
        }

        Assert.Equal(1, client.Reads);
    }

    // An alias over an index with the decimal field and one without it: the field can come into the second as another type, so the
    // filter throws.
    [Fact]
    public async Task An_alias_with_an_index_without_the_decimal_field_throws_NotSupportedException()
    {
        var alias = fixture.TestStore.AdjustCollectionName(nameof(An_alias_with_an_index_without_the_decimal_field_throws_NotSupportedException));
        await ElasticsearchRequests.CreateIndexAsync(Client, $"{alias}_a", /*lang=json,strict*/ """{"mappings":{"properties":{"price":{"type":"double"}}}}""");
        await ElasticsearchRequests.CreateIndexAsync(Client, $"{alias}_b", ElasticsearchRequests.TextIndex);
        foreach (var index in new[] { $"{alias}_a", $"{alias}_b" })
        {
            await ElasticsearchRequests.SendAsync(Client, HttpMethod.PUT, $"/{index}/_alias/{alias}");
        }

        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, PriceRecord>(alias);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Price > 9.5m, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains($"'{alias}_b'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("no field", exception.Message, StringComparison.Ordinal);
    }

    // Names with a dot on an index the connector creates: the mapping expands them into objects, and the read finds them.
    [Fact]
    public async Task Names_with_a_dot_read_the_fields_of_an_index_the_connector_creates()
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DottedRecord>(
            fixture.TestStore.AdjustCollectionName(nameof(Names_with_a_dot_read_the_fields_of_an_index_the_connector_creates)));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new DottedRecord { Key = "other", Price = 10m, Vector = new float[] { 0.6f, 0.8f, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

        var result = await collection.SearchAsync(Vector(4, 1, 0), top: 1, new() { Filter = r => r.Price > 5m }, Cancellation).SingleAsync(Cancellation);

        Assert.Equal(0.6d, Math.Round(result.Score!.Value, 2));
    }

    private const string MaxInnerProduct = "max_inner_product";


    // The vector field as Elasticsearch 9.3.3 writes it with the index options bbq_disk, which 8.19.12 does not know.
    private const string BbqDiskVector = /*lang=json,strict*/ """{"type":"dense_vector","dims":64,"index":true,"similarity":"cosine","index_options":{"type":"bbq_disk","cluster_size":384,"default_visit_percentage":0.0,"rescore_vector":{"oversample":3.0}}}""";

    // The vector field as Elasticsearch 9.3.3 writes it with the element type bfloat16, which 8.19.12 does not know.
    private const string Bfloat16Vector = /*lang=json,strict*/ """{"type":"dense_vector","element_type":"bfloat16","dims":4,"index":true,"similarity":"cosine","index_options":{"type":"flat"}}""";

    // The vector field as Elasticsearch 8.19.26 writes it.
    private const string FlatVector = /*lang=json,strict*/ """{"type":"dense_vector","dims":4,"index":true,"similarity":"cosine","index_options":{"type":"flat"}}""";

    // A field of the plugin mapper-annotated-text, which 8.19.12 does not know.
    private const string AnnotatedTextField = /*lang=json,strict*/ """{"type":"annotated_text"}""";

    // The mapping of a vector field of 4 dimensions with the similarity, for PUT {index}/_mapping.
    private static string VectorField(string similarity)
        => /*lang=json,strict*/ """{"properties":{"vector":{"type":"dense_vector","dims":4,"similarity":"SIMILARITY","index_options":{"type":"flat"}}}}"""
            .Fill("SIMILARITY", similarity);

    // A vector of the dimensions whose first two values are the ones given, and the rest 0.
    private static ReadOnlyMemory<float> Vector(int dimensions, float first, float second)
    {
        var vector = new float[dimensions];
        vector[0] = first;
        vector[1] = second;
        return vector;
    }

    // The same in a dense basis of unit vectors: the first takes the values 1 to 4 in turn, and the second alternates its sign,
    // made orthogonal to the first. A vector whose values are all equal, quantized alone in a segment by int4, scores 0.
    private static ReadOnlyMemory<float> DenseVector(int dimensions, float first, float second)
    {
        var u = Enumerable.Range(0, dimensions).Select(i => 1d + (i % 4)).ToArray();
        var uNorm = Math.Sqrt(u.Sum(x => x * x));
        u = u.Select(x => x / uNorm).ToArray();

        var v = Enumerable.Range(0, dimensions).Select(i => i % 2 == 0 ? 1d : -1d).ToArray();
        var projection = v.Zip(u, (a, b) => a * b).Sum();
        v = v.Zip(u, (a, b) => a - (projection * b)).ToArray();
        var vNorm = Math.Sqrt(v.Sum(x => x * x));

        return u.Zip(v, (a, b) => (float)((first * a) + (second * b / vNorm))).ToArray();
    }

    private static VectorStoreCollectionDefinition Definition(string distanceFunction, string indexKind, int dimensions) => new()
    {
        Properties =
        [
            new VectorStoreKeyProperty("Key", typeof(string)),
            new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), dimensions) { DistanceFunction = distanceFunction, IndexKind = indexKind }
        ]
    };

    // A collection the connector creates, with the records "same", the first unit vector, and "other", at a dot product of 0.6 and
    // a distance of the square root of 0.8 from it: sparse vectors for 4 dimensions, dense ones for more.
    private async Task<VectorStoreCollection<object, Dictionary<string, object?>>> CreateCollectionAsync(string name, string distanceFunction, string indexKind, int dimensions, bool twoSegments = false)
    {
        Func<int, float, float, ReadOnlyMemory<float>> vector = dimensions == 4 ? Vector : DenseVector;
        var collection = fixture.TestStore.DefaultVectorStore.GetDynamicCollection(fixture.TestStore.AdjustCollectionName(name), Definition(distanceFunction, indexKind, dimensions));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        if (twoSegments)
        {
            await collection.UpsertAsync(new Dictionary<string, object?> { ["Key"] = "same", ["Vector"] = vector(dimensions, 1, 0) }, Cancellation);
            await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
            await collection.UpsertAsync(new Dictionary<string, object?> { ["Key"] = "other", ["Vector"] = vector(dimensions, 0.6f, 0.8f) }, Cancellation);
        }
        else
        {
            await collection.UpsertAsync(
            [
                new Dictionary<string, object?> { ["Key"] = "same", ["Vector"] = vector(dimensions, 1, 0) },
                new Dictionary<string, object?> { ["Key"] = "other", ["Vector"] = vector(dimensions, 0.6f, 0.8f) },
            ], Cancellation);
        }

        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
        return collection;
    }

    // An index created by hand with a vector field of the element type, holding the record [1, 2, 3, 4], and a dynamic collection
    // on it with the distance function.
    private async Task<VectorStoreCollection<object, Dictionary<string, object?>>> CreateElementIndexAsync(string name, string elementType, int dimensions, string similarity, string distanceFunction)
    {
        name = fixture.TestStore.AdjustCollectionName(name);
        var mapping = /*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":"DIMENSIONS","element_type":"ELEMENT","similarity":"SIMILARITY","index_options":{"type":"flat"}}}}}"""
            .Fill("\"DIMENSIONS\"", dimensions.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Fill("ELEMENT", elementType)
            .Fill("SIMILARITY", similarity);
        await ElasticsearchRequests.CreateIndexAsync(Client, name, mapping);
        await ElasticsearchRequests.WriteDocumentAsync(Client, name, "same", /*lang=json,strict*/ """{"vector":[1,2,3,4]}""");
        return fixture.TestStore.DefaultVectorStore.GetDynamicCollection(name, Definition(distanceFunction, IndexKind.Flat, dimensions: 4));
    }

    // An index created by hand with a vector field of 4 dimensions and the similarity, holding one record, and in the alias if any.
    private async Task<string> CreateIndexAsync(string name, string similarity, (string Key, float[] Vector) record, string? alias = null)
    {
        name = fixture.TestStore.AdjustCollectionName(name);
        await ElasticsearchRequests.CreateVectorIndexAsync(Client, name, similarity, record.Key, record.Vector, alias);
        return name;
    }

    public sealed class DottedRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [JsonPropertyName("meta.price")]
        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

        [JsonPropertyName("emb.v")]
        [VectorStoreVector(4, DistanceFunction = DistanceFunction.DotProductSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    public sealed class CommaRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [JsonPropertyName("price,eur")]
        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    public sealed class PriceRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    public sealed class TextRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsFullTextIndexed = true)]
        public string Text { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public decimal? Discount { get; set; }

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.DotProductSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    // Answers the read of the mapping as Elasticsearch does, from the fields the test gives: the vector field, and a field notes if
    // any. Keeps the fields the read asked for.
    private sealed class CannedMappingClient(ElasticsearchClient client, string vector, string? notes) : CountingElasticsearchClient(client)
    {
        private readonly Dictionary<string, string> _fields = notes is null ? new() { ["vector"] = vector } : new() { ["vector"] = vector, ["notes"] = notes };

        public IReadOnlyList<string> Fields { get; private set; } = [];

        protected override Task<string> ReadFieldMappingsAsync(string indexName, IEnumerable<string> fieldNames, CancellationToken cancellationToken)
        {
            Fields = fieldNames.ToList();
            var mappings = Fields.Where(_fields.ContainsKey).Select(name => $"\"{name}\":{{\"full_name\":\"{name}\",\"mapping\":{{\"{name}\":{_fields[name]}}}}}");
            return Task.FromResult($"{{\"{indexName}\":{{\"mappings\":{{{string.Join(",", mappings)}}}}}}}");
        }
    }

    // Every read of the mapping finds no field, as a read of an index whose field has not come yet.
    private sealed class FieldLessClient(ElasticsearchClient client) : CountingElasticsearchClient(client)
    {
        protected override Task<string> ReadFieldMappingsAsync(string indexName, IEnumerable<string> fieldNames, CancellationToken cancellationToken)
            => Task.FromResult(ElasticsearchRequests.FieldMappingsWithoutFields(indexName));
    }

    // Every read of the mapping waits until the test opens the gate, before it reads or after it, and gives up when its caller
    // cancels.
    private sealed class GatedClient(ElasticsearchClient client, bool readFirst) : CountingElasticsearchClient(client)
    {
        private readonly TaskCompletionSource<bool> _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _waiting;

        public void Open() => _gate.TrySetResult(true);

        // Waits until the reads have started and wait at the gate, or for at most 5 seconds.
        public async Task WaitForReadsAsync(int reads)
        {
            for (var waited = 0; Volatile.Read(ref _waiting) < reads && waited < 5000; waited += 20)
            {
                await Task.Delay(20, Cancellation);
            }
        }

        protected override async Task<string> ReadFieldMappingsAsync(string indexName, IEnumerable<string> fieldNames, CancellationToken cancellationToken)
        {
            var json = readFirst ? await base.ReadFieldMappingsAsync(indexName, fieldNames, cancellationToken) : null;
            Interlocked.Increment(ref _waiting);
            await WaitAsync(_gate.Task, cancellationToken);
            return json ?? await base.ReadFieldMappingsAsync(indexName, fieldNames, cancellationToken);
        }

        // Task.WaitAsync, which net472 lacks.
        private static async Task WaitAsync(Task task, CancellationToken cancellationToken)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelled.TrySetCanceled(cancellationToken)))
            {
                await await Task.WhenAny(task, cancelled.Task);
            }
        }
    }
}
