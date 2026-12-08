// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Text.Json;
using System.Text.Json.Nodes;

using Elastic.Clients.Elasticsearch;
using Elastic.Transport.Extensions;

namespace Elastic.Elasticsearch.VectorData;

/// <summary>
/// Serializes values as the source serializer of the client writes them into a document.
/// </summary>
internal static class ElasticsearchSourceSerializer
{
    /// <summary>
    /// Serializes a value to a JSON node with the source serializer of the client.
    /// </summary>
    /// <typeparam name="T">The type the value is serialized as.</typeparam>
    /// <param name="settings">The settings of the client.</param>
    /// <param name="value">The value.</param>
    /// <returns>The JSON node of the value.</returns>
    public static JsonNode? SerializeToNode<T>(IElasticsearchClientSettings settings, T value)
    {
        // TODO: Add SerializeToNode extension in Elastic.Transport.

        if (settings.SourceSerializer.TryGetJsonSerializerOptions(out var options))
        {
            return JsonSerializer.SerializeToNode(value, options);
        }

        using var stream = settings.MemoryStreamFactory.Create();

        settings.SourceSerializer.Serialize(value, stream);
        stream.Position = 0;

        return settings.SourceSerializer.Deserialize<JsonNode>(stream);
    }
}
