// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Clients.Elasticsearch;
using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;
using Elastic.Transport;

using Microsoft.Extensions.VectorData;

using Testcontainers.Elasticsearch;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// An API key that can only read the index, as a search application often has: it cannot read the mapping.
public class ElasticsearchReadOnlyKeyTests(ElasticsearchReadOnlyKeyTests.SecuredElasticsearch elasticsearch)
    : IClassFixture<ElasticsearchReadOnlyKeyTests.SecuredElasticsearch>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SearchAsync_with_a_read_only_key_scores_by_the_distance_function_of_the_property()
    {
        const string name = "read_only_key";

        // The collection, with the user of the container.
        using (var store = new ElasticsearchVectorStore(elasticsearch.CreateClient(), ownsClient: true))
        {
            var collection = store.GetCollection<string, Record>(name);
            await collection.EnsureCollectionDeletedAsync(Cancellation);
            await collection.EnsureCollectionExistsAsync(Cancellation);
            await collection.UpsertAsync(
            [
                new Record { Key = "same", Vector = new float[] { 1, 0, 0, 0 } },
                new Record { Key = "orthogonal", Vector = new float[] { 0, 1, 0, 0 } },
            ], Cancellation);
            await elasticsearch.RequestAsync(Transport.HttpMethod.POST, $"/{name}/_refresh");
        }

        // The search, with a key that has the privilege read on the index only.
        var key = await elasticsearch.CreateReadOnlyApiKeyAsync(name);
        using var readOnlyStore = new ElasticsearchVectorStore(elasticsearch.CreateClient(new ApiKey(key)), ownsClient: true);
        var readOnly = readOnlyStore.GetCollection<string, Record>(name);

        var results = await readOnly.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 2, cancellationToken: Cancellation).ToListAsync(Cancellation);

        Assert.Equal(["same", "orthogonal"], results.Select(r => r.Record.Key));
        Assert.Equal([1d, 0d], results.Select(r => Math.Round(r.Score!.Value, 2)));
    }

    // DotProductSimilarity: an index of Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 has dot_product, one of this connector
    // max_inner_product, and a key with read only cannot tell which. The search says so, and the option of 0.3.1 still works.
    [Fact]
    public async Task SearchAsync_with_a_read_only_key_and_DotProductSimilarity_throws_InvalidOperationException()
    {
        const string name = "read_only_key_dot_product";

        // An index as 0.3.1 created it.
        await elasticsearch.RequestAsync(Transport.HttpMethod.DELETE, $"/{name}");
        const string mapping = /*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":true,"similarity":"dot_product","index_options":{"type":"flat"}}}}}""";
        await elasticsearch.RequestAsync(Transport.HttpMethod.PUT, $"/{name}", mapping);
        await elasticsearch.RequestAsync(Transport.HttpMethod.PUT, $"/{name}/_doc/same?refresh=true", /*lang=json,strict*/ """{"vector":[1,0,0,0]}""");

        var key = await elasticsearch.CreateReadOnlyApiKeyAsync(name);
        using var readOnlyStore = new ElasticsearchVectorStore(elasticsearch.CreateClient(new ApiKey(key)), ownsClient: true);
        var readOnly = readOnlyStore.GetCollection<string, DotProductRecord>(name);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => readOnly.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("view_index_metadata", exception.Message, StringComparison.Ordinal);
        Assert.Contains("SemanticKernelConnectorCompatibility", exception.Message, StringComparison.Ordinal);

        using var compatibleStore = new ElasticsearchVectorStore(
            elasticsearch.CreateClient(new ApiKey(key)), ownsClient: true, new() { SemanticKernelConnectorCompatibility = true });
        var result = await compatibleStore.GetCollection<string, DotProductRecord>(name)
            .SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
    }

    // The search that cannot score throws before it searches, at every call.
    [Fact]
    public async Task SearchAsync_with_a_read_only_key_and_DotProductSimilarity_throws_before_searching()
    {
        const string name = "read_only_key_before_search";

        const string mapping = /*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":true,"similarity":"dot_product","index_options":{"type":"flat"}}}}}""";
        await elasticsearch.RequestAsync(Transport.HttpMethod.DELETE, $"/{name}");
        await elasticsearch.RequestAsync(Transport.HttpMethod.PUT, $"/{name}", mapping);
        await elasticsearch.RequestAsync(Transport.HttpMethod.PUT, $"/{name}/_doc/same?refresh=true", /*lang=json,strict*/ """{"vector":[1,0,0,0]}""");

        var key = await elasticsearch.CreateReadOnlyApiKeyAsync(name);
        var client = new CountingElasticsearchClient(elasticsearch.CreateClient(new ApiKey(key)));
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Equal(0, client.Searches);
    }

    // The privilege given after the error: the same collection reads the mapping at the next search, and scores right.
    [Fact]
    public async Task SearchAsync_reads_the_mapping_again_after_the_privilege_is_given()
    {
        const string name = "read_only_key_granted";

        const string mapping = /*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":true,"similarity":"dot_product","index_options":{"type":"flat"}}}}}""";
        await elasticsearch.RequestAsync(Transport.HttpMethod.DELETE, $"/{name}");
        await elasticsearch.RequestAsync(Transport.HttpMethod.PUT, $"/{name}", mapping);
        await elasticsearch.RequestAsync(Transport.HttpMethod.PUT, $"/{name}/_doc/same?refresh=true", /*lang=json,strict*/ """{"vector":[1,0,0,0]}""");

        var key = await elasticsearch.CreateReadOnlyApiKeyAsync(name);
        using var store = new ElasticsearchVectorStore(elasticsearch.CreateClient(new ApiKey(key)), ownsClient: true);
        var collection = store.GetCollection<string, DotProductRecord>(name);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        await elasticsearch.GrantViewIndexMetadataAsync(key, name);

        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
    }

    // A comparison on a decimal needs the mapping, which tells a double of this version from the keyword of 0.3.1.
    [Fact]
    public async Task A_comparison_on_a_decimal_with_a_read_only_key_throws_NotSupportedException()
    {
        const string name = "read_only_key_decimal";

        // The collection, with the user of the container: the index maps the decimal as double.
        using (var store = new ElasticsearchVectorStore(elasticsearch.CreateClient(), ownsClient: true))
        {
            var collection = store.GetCollection<string, DecimalRecord>(name);
            await collection.EnsureCollectionDeletedAsync(Cancellation);
            await collection.EnsureCollectionExistsAsync(Cancellation);
            await collection.UpsertAsync(new DecimalRecord { Key = "two_digits", Price = 8.50m, Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
            await elasticsearch.RequestAsync(Transport.HttpMethod.POST, $"/{name}/_refresh");
        }

        var key = await elasticsearch.CreateReadOnlyApiKeyAsync(name);
        using var readOnlyStore = new ElasticsearchVectorStore(elasticsearch.CreateClient(new ApiKey(key)), ownsClient: true);
        var readOnly = readOnlyStore.GetCollection<string, DecimalRecord>(name);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => readOnly.GetAsync(r => r.Price == 8.5m, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("view_index_metadata", exception.Message, StringComparison.Ordinal);
    }

    public sealed class DecimalRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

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

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    // Elasticsearch with security on, as the image starts by default: HTTPS, the user elastic and API keys.
    public sealed class SecuredElasticsearch : IAsyncLifetime
    {
        private readonly ElasticsearchContainer _container = new ElasticsearchBuilder("docker.elastic.co/elasticsearch/elasticsearch:8.19.26").Build();

        public async ValueTask InitializeAsync() => await _container.StartAsync();

        public async ValueTask DisposeAsync() => await _container.DisposeAsync();

        public ElasticsearchClient CreateClient(AuthorizationHeader? authentication = null)
        {
            var connection = new Uri(_container.GetConnectionString());
            var settings = new ElasticsearchClientSettings(new SingleNodePool(new Uri($"https://{connection.Host}:{connection.Port}")))
                .ServerCertificateValidationCallback(CertificateValidations.AllowAll)
                .Authentication(authentication ?? new BasicAuthentication(ElasticsearchBuilder.DefaultUsername, ElasticsearchBuilder.DefaultPassword));
            return new ElasticsearchClient(settings);
        }

        public async Task<string> RequestAsync(Transport.HttpMethod method, string path, string? body = null)
        {
            var client = CreateClient();
            var response = await client.Transport.RequestAsync<StringResponse>(method, path, body is null ? null : PostData.String(body));
            return response.Body;
        }

        // An API key whose only privilege is read on the index.
        public async Task<string> CreateReadOnlyApiKeyAsync(string index)
        {
            var body = await RequestAsync(
                Transport.HttpMethod.POST,
                "/_security/api_key",
                /*lang=json,strict*/ $$$$"""{"name":"read-only","role_descriptors":{"read":{"indices":[{"names":["{{{{index}}}}"],"privileges":["read"]}]}}}""");
            return System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("encoded").GetString()!;
        }

        // Gives the API key the privilege view_index_metadata on the index too, as an administrator would after the error.
        public async Task GrantViewIndexMetadataAsync(string encodedKey, string index)
        {
            var id = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encodedKey)).Split(':')[0];
            var body = /*lang=json,strict*/ $$$$"""{"role_descriptors":{"read":{"indices":[{"names":["{{{{index}}}}"],"privileges":["read","view_index_metadata"]}]}}}""";
            await RequestAsync(Transport.HttpMethod.PUT, $"/_security/api_key/{id}", body);
        }
    }
}
