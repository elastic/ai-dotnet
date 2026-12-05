// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Clients.Elasticsearch;
using Elastic.Transport;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

// Requests to Elasticsearch without the connector, for the tests that prepare or read an index by hand. A request that fails
// throws, so that a test does not go on with an index it did not get.
internal static class ElasticsearchRequests
{
    // An index with a vector field of 4 dimensions and dot_product, as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 created
    // one for DotProductSimilarity.
    public static string DotProductIndex => VectorIndex("dot_product");

    // An index with a vector field of 4 dimensions and the similarity.
    public static string VectorIndex(string similarity)
        => /*lang=json,strict*/ """{"mappings":{"properties":{"vector":{"type":"dense_vector","dims":4,"index":true,"similarity":"SIMILARITY","index_options":{"type":"flat"}}}}}"""
            .Fill("SIMILARITY", similarity);

    // Puts a value in place of a placeholder of a JSON template; net472 has no string.Replace that takes a StringComparison.
    public static string Fill(this string template, string placeholder, string value)
#if NET
        => template.Replace(placeholder, value, StringComparison.Ordinal);
#else
        => template.Replace(placeholder, value);
#endif

    // Sends a request, and throws for a status that is not a success.
    public static async Task<string> SendAsync(ElasticsearchClient client, HttpMethod method, string path, string? body = null)
    {
        var response = await client.Transport.RequestAsync<StringResponse>(
            method, path, body is null ? null : PostData.String(body), TestContext.Current.CancellationToken);

        return response.ApiCallDetails.HasSuccessfulStatusCode
            ? response.Body
            : throw new InvalidOperationException($"{method} {path} answered {response.ApiCallDetails.HttpStatusCode}: {response.Body}");
    }

    // Creates the index with the mapping, after deleting the index of an earlier run.
    public static async Task CreateIndexAsync(ElasticsearchClient client, string index, string mapping)
    {
        await SendAsync(client, HttpMethod.DELETE, $"/{index}?ignore_unavailable=true");
        await SendAsync(client, HttpMethod.PUT, $"/{index}", mapping);
    }

    public static Task<string> GetMappingAsync(ElasticsearchClient client, string index)
        => SendAsync(client, HttpMethod.GET, $"/{index}/_mapping");

    // An index without a vector field, as one created before its documents.
    public const string TextIndex = /*lang=json,strict*/ """{"mappings":{"properties":{"text":{"type":"text"}}}}""";

    // An index created by hand with a vector field of 4 dimensions and the similarity, holding one record, and in the alias if any.
    public static async Task CreateVectorIndexAsync(ElasticsearchClient client, string name, string similarity, string key = "same", float[]? vector = null, string? alias = null)
    {
        await CreateIndexAsync(client, name, VectorIndex(similarity));
        await WriteDocumentAsync(client, name, key, "{\"vector\":[" + string.Join(",", (vector ?? [1, 0, 0, 0]).Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]}");
        if (alias is not null)
        {
            await SendAsync(client, HttpMethod.PUT, $"/{name}/_alias/{alias}");
        }
    }

    // A document whose vector is the first unit vector of 4 dimensions.
    public const string UnitVectorDocument = /*lang=json,strict*/ """{"vector":[1,0,0,0]}""";

    // Writes a document by hand, which searches find at once.
    public static Task<string> WriteDocumentAsync(ElasticsearchClient client, string index, string id, string document = UnitVectorDocument)
        => SendAsync(client, HttpMethod.PUT, $"/{index}/_doc/{Uri.EscapeDataString(id)}?refresh=true", document);

    // Makes the writes of the connector visible to searches.
    public static Task<string> RefreshAsync(ElasticsearchClient client, string index)
        => SendAsync(client, HttpMethod.POST, $"/{index}/_refresh");

    // The response of a read of field mappings in an index that has none of the fields, as before the first document.
    public static string FieldMappingsWithoutFields(string index)
        => /*lang=json,strict*/ $$$$"""{"{{{{index}}}}":{"mappings":{}}}""";
}
