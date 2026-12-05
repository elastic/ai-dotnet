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

    [Fact]
    public async Task Contains_compares_numbers()
    {
        var collection = await CreateCollectionAsync(nameof(Contains_compares_numbers), compatibility: false);

        Assert.Equal(["two_digits"], await GetKeysAsync(collection, r => Prices.Contains(r.Price)));
    }

    // With SemanticKernelConnectorCompatibility a new index keeps the keyword mapping of 0.3.1.
    [Fact]
    public async Task Compatibility_keeps_the_keyword_mapping()
    {
        var collection = await CreateCollectionAsync(nameof(Compatibility_keeps_the_keyword_mapping), compatibility: true);

        Assert.Contains("\"price\":{\"type\":\"keyword\"}", await ElasticsearchRequests.GetMappingAsync(ElasticsearchTestStore.Instance.Client, collection.Name), StringComparison.Ordinal);
    }

    // An index of Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 maps a decimal as keyword, which compares text: 8.5 does not
    // find 8.50, and 10 is less than 9.5. Without SemanticKernelConnectorCompatibility a comparison throws after the collection reads
    // the mapping.
    [Fact]
    public async Task Comparisons_on_a_keyword_decimal_throw_NotSupportedException()
    {
        var name = (await CreateCollectionAsync("keyword_decimal", compatibility: true)).Name;
        var collection = ElasticsearchTestStore.Instance.GetVectorStore(new()).GetCollection<string, Record>(name);

        await Assert.ThrowsAsync<NotSupportedException>(() => GetKeysAsync(collection, r => r.Price == 8.5m));
        await Assert.ThrowsAsync<NotSupportedException>(() => GetKeysAsync(collection, r => r.Price > 9.5m));
        await Assert.ThrowsAsync<NotSupportedException>(() => GetKeysAsync(collection, r => Prices.Contains(r.Price)));
    }

    // SemanticKernelConnectorCompatibility compares a decimal as 0.3.1 did on its keyword field: an equality and Contains throw the
    // exception of 0.3.1, with its message, and an ordering compares text, so 10.0 is not greater than 9.5, and both 8.50 and 10.0
    // are at most 9.5. The same filters on 0.3.1 give the same results.
    [Fact]
    public async Task Compatibility_compares_a_keyword_decimal_as_0_3_1()
    {
        var collection = await CreateCollectionAsync(nameof(Compatibility_compares_a_keyword_decimal_as_0_3_1), compatibility: true);

        foreach (var filter in new System.Linq.Expressions.Expression<Func<Record, bool>>[] { r => r.Price == 8.5m, r => r.Price != 8.5m, r => Prices.Contains(r.Price) })
        {
            var exception = await Assert.ThrowsAsync<NotSupportedException>(() => GetKeysAsync(collection, filter));

            Assert.Equal(DecimalMessageOf031, exception.Message);
        }

        Assert.Empty(await GetKeysAsync(collection, r => r.Price > 9.5m));
        Assert.Equal(["ten", "two_digits"], await GetKeysAsync(collection, r => r.Price <= 9.5m));
    }

    // The message of the exception 0.3.1 threw for an equality or Contains on a decimal.
    private const string DecimalMessageOf031 = "Unsupported value type 'Decimal'.";

    // SemanticKernelConnectorCompatibility refuses a comparison on a decimal also where the index maps it as double, as 0.3.1 did.
    [Fact]
    public async Task Compatibility_refuses_comparisons_on_a_double_decimal()
    {
        var name = (await CreateCollectionAsync(nameof(Compatibility_refuses_comparisons_on_a_double_decimal), compatibility: false)).Name;
        var collection = ElasticsearchTestStore.Instance.GetVectorStore(new() { SemanticKernelConnectorCompatibility = true })
            .GetCollection<string, Record>(name);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(() => GetKeysAsync(collection, r => r.Price == 8.5m));

        Assert.Equal(DecimalMessageOf031, exception.Message);
    }

    // The collection reads the mapping for a filter that compares a decimal only.
    [Fact]
    public async Task The_mapping_is_read_for_a_comparison_on_a_decimal_only()
    {
        var name = (await CreateCollectionAsync(nameof(The_mapping_is_read_for_a_comparison_on_a_decimal_only), compatibility: false)).Name;
        var client = new CountingElasticsearchClient(ElasticsearchTestStore.Instance.Client);
        using var collection = new ElasticsearchCollection<string, Record>(() => client, name);

        Assert.Equal(["ten"], await GetKeysAsync(collection, r => r.Name == "ten"));
        Assert.Equal(0, client.Reads);

        Assert.Equal(["two_digits"], await GetKeysAsync(collection, r => r.Price == 8.5m));
        Assert.Equal(1, client.Reads);
    }

    private static readonly decimal[] Prices = [8.5m];

    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync(string name, bool compatibility)
    {
        var store = ElasticsearchTestStore.Instance.GetVectorStore(new() { SemanticKernelConnectorCompatibility = compatibility });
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
