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

    // An argument the search cannot take throws before any request: before the embedding generator,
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

        Assert.Equal((0, 0), (generator.Calls, client.Searches));
    }

    // A distance function Elasticsearch has no similarity for throws NotSupportedException also on an index that exists.
    [Fact]
    public async Task SearchAsync_throws_NotSupportedException_for_an_unsupported_distance_function_on_an_existing_index()
    {
        var collection = await CreateIndexAsync("cosine", DistanceFunction.ManhattanDistance);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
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

        Assert.Equal(0, client.Searches);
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


    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync(string name)
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, Record>(fixture.TestStore.AdjustCollectionName(name));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);

        // The further the record, the lower its similarity to [1, 0, 0, 0].
        var records = Enumerable.Range(1, RecordCount).Select(i => new Record { Key = $"r{i}", Text = "foo", Vector = new float[] { 1, i / 10f, 0, 0 } }).ToList();
        await collection.UpsertAsync(records, Cancellation);

        // Not WaitForDataAsync: it waits for a search that returns every record, which is what the tests check.
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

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
