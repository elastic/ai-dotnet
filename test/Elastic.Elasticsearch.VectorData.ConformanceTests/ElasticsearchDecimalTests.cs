// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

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
        var collection = await CreateCollectionAsync(nameof(Equal_compares_the_number_not_its_text));

        Assert.Equal(["two_digits"], await GetKeysAsync(collection, r => r.Price == 8.5m));
        Assert.Equal(["two_digits"], await GetKeysAsync(collection, r => r.Price == 8.50m));
    }

    [Fact]
    public async Task GreaterThan_compares_numbers()
    {
        var collection = await CreateCollectionAsync(nameof(GreaterThan_compares_numbers));

        Assert.Equal(["ten"], await GetKeysAsync(collection, r => r.Price > 9.5m));
    }

    [Fact]
    public async Task Contains_compares_numbers()
    {
        var collection = await CreateCollectionAsync(nameof(Contains_compares_numbers));

        Assert.Equal(["two_digits"], await GetKeysAsync(collection, r => Prices.Contains(r.Price)));
    }

    private static readonly decimal[] Prices = [8.5m];

    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync(string name)
    {
        var store = fixture.TestStore.DefaultVectorStore;
        var collection = store.GetCollection<string, Record>(fixture.TestStore.AdjustCollectionName(name));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(
        [
            new Record { Key = "two_digits", Name = "two_digits", Price = 8.50m, Vector = new float[] { 1, 0, 0, 0 } },
            new Record { Key = "ten", Name = "ten", Price = 10.0m, Vector = new float[] { 0, 1, 0, 0 } },
        ], Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
        return collection;
    }

    private static async Task<List<string>> GetKeysAsync(VectorStoreCollection<string, Record> collection, System.Linq.Expressions.Expression<Func<Record, bool>> filter)
        => (await collection.GetAsync(filter, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation)).Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal).ToList();

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public string Name { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
