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

    // Without the mapping, no distance function can check the similarity of the index, so a score could be wrong without a sign:
    // every search throws before it generates the vector or searches, and names the privilege and the option. The collection keeps
    // nothing, so each search reads again.
    [Theory]
    [InlineData(DistanceFunction.CosineSimilarity)]
    [InlineData(DistanceFunction.CosineDistance)]
    [InlineData(DistanceFunction.DotProductSimilarity)]
    [InlineData(DistanceFunction.NegativeDotProductSimilarity)]
    [InlineData("max_inner_product")]
    [InlineData(DistanceFunction.EuclideanDistance)]
    [InlineData(DistanceFunction.EuclideanSquaredDistance)]
    public async Task SearchAsync_with_a_read_only_key_throws_InvalidOperationException_for_every_distance_function(string distanceFunction)
    {
        const string name = "read_only_key";

        // The collection, with the user of the container.
        using (var store = new ElasticsearchVectorStore(elasticsearch.CreateClient(), ownsClient: true))
        {
            var collection = store.GetCollection<string, Record>(name);
            await collection.EnsureCollectionDeletedAsync(Cancellation);
            await collection.EnsureCollectionExistsAsync(Cancellation);
            await collection.UpsertAsync(new Record { Key = "same", Vector = new float[] { 1, 0, 0, 0 } }, Cancellation);
            await elasticsearch.RefreshAsync(name);
        }

        // The searches, with a key that has the privilege read on the index only.
        var key = await elasticsearch.CreateReadOnlyApiKeyAsync(name);
        var client = new CountingElasticsearchClient(elasticsearch.CreateClient(new ApiKey(key)), ownsClient: true);
        var generator = new CountingEmbeddingGenerator();
        using var readOnly = new ElasticsearchDynamicCollection(() => client, name, new()
        {
            EmbeddingGenerator = generator,
            Definition = new()
            {
                Properties =
                [
                    new VectorStoreKeyProperty("Key", typeof(string)),
                    new VectorStoreVectorProperty("Vector", typeof(string), 4) { DistanceFunction = distanceFunction, IndexKind = IndexKind.Flat }
                ]
            }
        });

        for (var search = 0; search < 2; search++)
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => readOnly.SearchAsync("[1, 0, 0, 0]", top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

            Assert.Contains("view_index_metadata", exception.Message, StringComparison.Ordinal);
            Assert.Contains("SemanticKernelConnectorCompatibility", exception.Message, StringComparison.Ordinal);
        }

        Assert.Equal((2, 0, 0), (client.Reads, client.Searches, generator.Calls));
    }

    // DotProductSimilarity: an index of Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 has dot_product, one of this connector
    // max_inner_product, and a key with read only cannot tell which. The search says so, and the option of 0.3.1 still works.
    [Fact]
    public async Task SearchAsync_with_a_read_only_key_and_DotProductSimilarity_throws_InvalidOperationException()
    {
        const string name = "read_only_key_dot_product";

        // An index as 0.3.1 created it.
        await elasticsearch.CreateDotProductIndexAsync(name);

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

        await elasticsearch.CreateDotProductIndexAsync(name);

        var key = await elasticsearch.CreateReadOnlyApiKeyAsync(name);
        var client = new CountingElasticsearchClient(elasticsearch.CreateClient(new ApiKey(key)), ownsClient: true);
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

        await elasticsearch.CreateDotProductIndexAsync(name);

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
            await elasticsearch.RefreshAsync(name);
        }

        var key = await elasticsearch.CreateReadOnlyApiKeyAsync(name);
        var client = new CountingElasticsearchClient(elasticsearch.CreateClient(new ApiKey(key)), ownsClient: true);
        using var readOnly = new ElasticsearchCollection<string, DecimalRecord>(() => client, name);

        // The collection keeps nothing, so each filter reads again.
        for (var filter = 0; filter < 2; filter++)
        {
            var exception = await Assert.ThrowsAsync<NotSupportedException>(
                () => readOnly.GetAsync(r => r.Price == 8.5m, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

            Assert.Contains("view_index_metadata", exception.Message, StringComparison.Ordinal);
        }

        Assert.Equal(2, client.Reads);

        // Once the key has the privilege, the same collection reads the mapping and compares the number.
        await elasticsearch.GrantViewIndexMetadataAsync(key, name);

        Assert.Equal("two_digits", (await readOnly.GetAsync(r => r.Price == 8.5m, top: 10, cancellationToken: Cancellation).SingleAsync(Cancellation)).Key);
    }

    // Wrong or expired credentials are not a missing privilege: the read of the mapping fails with the 401 of Elasticsearch, as
    // every request of the client would, for every distance function and for a filter on a decimal.
    [Fact]
    public async Task Wrong_credentials_fail_the_read_of_the_mapping_with_the_401_of_Elasticsearch()
    {
        const string name = "wrong_credentials";

        await elasticsearch.CreateDotProductIndexAsync(name);

        using var store = new ElasticsearchVectorStore(elasticsearch.CreateClient(new BasicAuthentication(ElasticsearchBuilder.DefaultUsername, "wrong")), ownsClient: true);
        var operations = new Func<Task>[]
        {
            () => store.GetCollection<string, DotProductRecord>(name).SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask(),
            () => store.GetCollection<string, Record>(name).SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask(),
            () => store.GetCollection<string, DecimalRecord>(name).GetAsync(r => r.Price == 8.5m, top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask(),
        };

        foreach (var operation in operations)
        {
            var exception = await Assert.ThrowsAsync<VectorStoreException>(operation);

            Assert.Equal("indices.get_field_mapping", exception.OperationName);
            Assert.Equal(401, (exception.InnerException as TransportException)?.ApiCallDetails?.HttpStatusCode);
        }
    }

    // A 401 keeps nothing: once the credentials work, the next search reads the mapping and scores by it.
    [Fact]
    public async Task A_401_keeps_nothing_and_the_next_search_reads_the_mapping()
    {
        const string name = "wrong_credentials_once";

        await elasticsearch.CreateDotProductIndexAsync(name);

        var client = new WrongCredentialsOnceClient(elasticsearch.CreateClient(), elasticsearch.CreateClient(new BasicAuthentication(ElasticsearchBuilder.DefaultUsername, "wrong")));
        using var collection = new ElasticsearchCollection<string, DotProductRecord>(() => client, name);

        var exception = await Assert.ThrowsAsync<VectorStoreException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        var result = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(401, (exception.InnerException as TransportException)?.ApiCallDetails?.HttpStatusCode);
        Assert.Equal(1d, Math.Round(result.Score!.Value, 2));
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

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Flat)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    // The first read of the mapping goes with wrong credentials, as after a key expired and before a new one came; the client
    // owns both.
    private sealed class WrongCredentialsOnceClient(ElasticsearchClient client, ElasticsearchClient wrongCredentials) : CountingElasticsearchClient(client, ownsClient: true)
    {
        private readonly MockableElasticsearchClient _wrongCredentials = new(wrongCredentials, ownsClient: true);

        protected override Task<string> ReadFieldMappingsAsync(string indexName, IEnumerable<string> fieldNames, CancellationToken cancellationToken)
            => Reads == 1
                ? _wrongCredentials.GetFieldMappingsAsync(indexName, fieldNames, cancellationToken)
                : base.ReadFieldMappingsAsync(indexName, fieldNames, cancellationToken);
    }

    // Elasticsearch with security on, as the image starts by default: HTTPS, the user elastic and API keys.
    public sealed class SecuredElasticsearch : IAsyncLifetime
    {
        private readonly ElasticsearchContainer _container = new ElasticsearchBuilder(ElasticsearchTestStore.Image).Build();

        // The client of the user of the container, for the requests that prepare the tests.
        private ElasticsearchClient? _administrator;

        public async ValueTask InitializeAsync()
        {
            await _container.StartAsync();
            _administrator = CreateClient();
        }

        public async ValueTask DisposeAsync()
        {
            _administrator?.ElasticsearchClientSettings.Dispose();
            await _container.DisposeAsync();
        }

        public ElasticsearchClient CreateClient(AuthorizationHeader? authentication = null)
        {
            var connection = new Uri(_container.GetConnectionString());
            var settings = new ElasticsearchClientSettings(new SingleNodePool(new Uri($"https://{connection.Host}:{connection.Port}")))
                .ServerCertificateValidationCallback(CertificateValidations.AllowAll)
                .Authentication(authentication ?? new BasicAuthentication(ElasticsearchBuilder.DefaultUsername, ElasticsearchBuilder.DefaultPassword));
            return new ElasticsearchClient(settings);
        }

        // A request with the user of the container; a status that is not a success throws.
        public Task<string> RequestAsync(HttpMethod method, string path, string? body = null)
            => ElasticsearchRequests.SendAsync(Administrator, method, path, body);

        // Makes the writes of the connector visible to searches.
        public Task<string> RefreshAsync(string index) => ElasticsearchRequests.RefreshAsync(Administrator, index);

        private ElasticsearchClient Administrator => _administrator ?? throw new InvalidOperationException("The container has not started.");

        // An index as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 created it for DotProductSimilarity, holding one record.
        public async Task CreateDotProductIndexAsync(string index)
        {
            await RequestAsync(HttpMethod.DELETE, $"/{index}?ignore_unavailable=true");
            await RequestAsync(HttpMethod.PUT, $"/{index}", ElasticsearchRequests.DotProductIndex);
            await ElasticsearchRequests.WriteDocumentAsync(Administrator, index, "same");
        }

        // An API key whose only privilege is read on the index.
        public async Task<string> CreateReadOnlyApiKeyAsync(string index)
        {
            var body = await RequestAsync(
                HttpMethod.POST,
                "/_security/api_key",
                /*lang=json,strict*/ $$$$"""{"name":"read-only","role_descriptors":{"read":{"indices":[{"names":["{{{{index}}}}"],"privileges":["read"]}]}}}""");
            return System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("encoded").GetString()!;
        }

        // Gives the API key the privilege view_index_metadata on the index too, as an administrator would after the error.
        public async Task GrantViewIndexMetadataAsync(string encodedKey, string index)
        {
            var id = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encodedKey)).Split(':')[0];
            var body = /*lang=json,strict*/ $$$$"""{"role_descriptors":{"read":{"indices":[{"names":["{{{{index}}}}"],"privileges":["read","view_index_metadata"]}]}}}""";
            await RequestAsync(HttpMethod.PUT, $"/_security/api_key/{id}", body);
        }
    }
}
