// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// The Elasticsearch _score is a float: close to the query, a distance comes back as 0, and a quantized index scores
// approximately. A score threshold compares the exact distance, and a quantized index ranks the nearest records.
public class ElasticsearchScorePrecisionTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // A record at an angle of 0.0002 from the query, whose distance the float _score turns into 0: a threshold of 0 keeps the
    // exact record only, and a threshold above the distance keeps both, with the distance as the score.
    [Theory]
    [InlineData(DistanceFunction.EuclideanDistance, 2e-4)]
    [InlineData(DistanceFunction.EuclideanSquaredDistance, 4e-8)]
    [InlineData(DistanceFunction.CosineDistance, 2e-8)]
    public async Task A_threshold_compares_the_exact_distance(string distanceFunction, double distance)
    {
        var name = fixture.TestStore.AdjustCollectionName($"precision_{distanceFunction}".ToLowerInvariant());
        var collection = fixture.TestStore.DefaultVectorStore.GetDynamicCollection(name, Definition(distanceFunction, IndexKind.Flat, 4));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(
        [
            new Dictionary<string, object?> { ["Key"] = "same", ["Vector"] = new ReadOnlyMemory<float>([1, 0, 0, 0]) },
            new Dictionary<string, object?> { ["Key"] = "near", ["Vector"] = new ReadOnlyMemory<float>([(float)Math.Cos(2e-4), (float)Math.Sin(2e-4), 0, 0]) },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);
        var query = new ReadOnlyMemory<float>([1, 0, 0, 0]);

        var atZero = await collection.SearchAsync(query, top: 2, new() { ScoreThreshold = 0 }, Cancellation).ToListAsync(Cancellation);
        var above = await collection.SearchAsync(query, top: 2, new() { ScoreThreshold = distance * 2 }, Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same"], atZero.Select(r => r.Record["Key"]));
        Assert.Equal(["same", "near"], above.Select(r => r.Record["Key"]));
        Assert.Equal(distance, above[1].Score!.Value, distance / 2);
    }

    // 200 vectors of 64 dimensions: a search on an int4 index finds the 10 nearest records C# finds. A flat index compares
    // every vector, so only the quantization can miss one; an hnsw index finds approximate neighbors whatever the quantization.
    [Theory]
    [InlineData("int4_flat")]
    public async Task A_quantized_index_finds_the_nearest_records(string indexKind)
    {
        var random = new Random(7);
        float[] Unit()
        {
            var vector = Enumerable.Range(0, 64).Select(_ => (float)((random.NextDouble() * 2) - 1)).ToArray();
            var length = Math.Sqrt(vector.Sum(x => x * x));
            return vector.Select(x => (float)(x / length)).ToArray();
        }

        var vectors = Enumerable.Range(0, 200).Select(_ => Unit()).ToArray();
        var query = Unit();
        var name = fixture.TestStore.AdjustCollectionName($"precision_{indexKind}");
        var collection = fixture.TestStore.DefaultVectorStore.GetDynamicCollection(name, Definition(DistanceFunction.CosineSimilarity, indexKind, 64));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(
            vectors.Select((vector, i) => new Dictionary<string, object?> { ["Key"] = $"{i}", ["Vector"] = new ReadOnlyMemory<float>(vector) }).ToList(),
            Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(name);

        var expected = vectors.Select((vector, i) => (Key: $"{i}", Cosine: vector.Zip(query, (a, b) => (double)a * b).Sum()))
            .OrderByDescending(x => x.Cosine).Take(10).Select(x => x.Key).OrderBy(key => key, StringComparer.Ordinal);
        var actual = (await collection.SearchAsync(new ReadOnlyMemory<float>(query), top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation))
            .Select(r => (string)r.Record["Key"]!).OrderBy(key => key, StringComparer.Ordinal);

        Assert.Equal(expected, actual);
    }

    private static VectorStoreCollectionDefinition Definition(string distanceFunction, string indexKind, int dimensions) => new()
    {
        Properties =
        [
            new VectorStoreKeyProperty("Key", typeof(string)),
            new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), dimensions) { DistanceFunction = distanceFunction, IndexKind = indexKind }
        ]
    };
}
