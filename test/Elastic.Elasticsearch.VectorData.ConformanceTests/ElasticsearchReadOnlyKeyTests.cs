// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Clients.Elasticsearch;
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
    }
}
