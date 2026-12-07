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

// The scores of a search: the value of the distance function of the vector property, from the similarity of the index the
// connector creates for it.
public class ElasticsearchScoreTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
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

    // Names with a dot on an index the connector creates: the mapping expands them into objects, and a search with a filter
    // finds them.
    [Fact]
    public async Task Names_with_a_dot_search_an_index_the_connector_creates()
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, DottedRecord>(
            fixture.TestStore.AdjustCollectionName(nameof(Names_with_a_dot_search_an_index_the_connector_creates)));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(new DottedRecord { Key = "other", Price = 10m, Vector = new float[] { 0.6f, 0.8f, 0, 0 } }, Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

        var result = await collection.SearchAsync(Vector(4, 1, 0), top: 1, new() { Filter = r => r.Price > 5m }, Cancellation).SingleAsync(Cancellation);

        Assert.Equal(0.6d, Math.Round(result.Score!.Value, 2));
    }

    private const string MaxInnerProduct = "max_inner_product";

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
}
