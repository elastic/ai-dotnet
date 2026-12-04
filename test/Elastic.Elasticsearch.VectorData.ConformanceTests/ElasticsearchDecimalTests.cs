// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;
using Elastic.Transport;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// decimal values compare as numbers, which the conformance tests do not cover: they filter one value only, 8.5, by equality.
public class ElasticsearchDecimalTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Equal_compares_the_number_not_its_text()
    {
        var collection = await CreateCollectionAsync(nameof(Equal_compares_the_number_not_its_text), compatibility: false);

        Assert.Equal(["two_digits"], await GetKeysAsync(collection, r => r.Price == 8.5m));
        Assert.Equal(["two_digits"], await GetKeysAsync(collection, r => r.Price == 8.50m));
    }

    [Fact]
    public async Task GreaterThan_compares_numbers()
    {
        var collection = await CreateCollectionAsync(nameof(GreaterThan_compares_numbers), compatibility: false);

        Assert.Equal(["ten"], await GetKeysAsync(collection, r => r.Price > 9.5m));
    }

    // With SemanticKernelConnectorCompatibility a new index keeps the keyword mapping of 0.3.1.
    [Fact]
    public async Task Compatibility_keeps_the_keyword_mapping()
    {
        var collection = await CreateCollectionAsync(nameof(Compatibility_keeps_the_keyword_mapping), compatibility: true);

        Assert.Contains("\"price\":{\"type\":\"keyword\"}", await GetMappingAsync(collection.Name), StringComparison.Ordinal);
    }

    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync(string name, bool compatibility)
    {
        var store = ElasticsearchTestStore.Instance.GetVectorStore(new() { SemanticKernelConnectorCompatibility = compatibility });
        var collection = store.GetCollection<string, Record>(fixture.TestStore.AdjustCollectionName(name));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(
        [
            new Record { Key = "two_digits", Price = 8.50m, Vector = new float[] { 1, 0, 0, 0 } },
            new Record { Key = "ten", Price = 10.0m, Vector = new float[] { 0, 1, 0, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
        return collection;
    }

    private static async Task<List<string>> GetKeysAsync(VectorStoreCollection<string, Record> collection, System.Linq.Expressions.Expression<Func<Record, bool>> filter)
        => (await collection.GetAsync(filter, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation)).Select(r => r.Key).Order().ToList();

    private static async Task<string> GetMappingAsync(string index)
        => (await ElasticsearchTestStore.Instance.Client.Transport.RequestAsync<StringResponse>(Transport.HttpMethod.GET, $"/{index}/_mapping", Cancellation)).Body;

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
