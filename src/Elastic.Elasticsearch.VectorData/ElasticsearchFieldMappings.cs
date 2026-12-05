// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Elastic.Elasticsearch.VectorData;

/// <summary>
/// The mappings of fields as a collection read them, in each index the name of the collection resolves to: one index, or the
/// indices of an alias or a pattern. A collection whose client lacks the privilege view_index_metadata reads none.
/// </summary>
internal sealed class ElasticsearchFieldMappings
{
    private readonly Dictionary<string, Field> _fields;

    private ElasticsearchFieldMappings(IEnumerable<Field>? fields, bool isRemote = false)
    {
        _fields = fields?.ToDictionary(field => field.Name, StringComparer.Ordinal) ?? [];
        IsReadable = fields is not null;
        IsRemote = isRemote;
    }

    /// <summary>
    /// Gets the mappings of a collection whose client lacks the privilege view_index_metadata, which the read needs.
    /// </summary>
    public static ElasticsearchFieldMappings Unreadable { get; } = new(null);

    /// <summary>
    /// Gets the mappings of a collection whose name is an index on a remote cluster: Elasticsearch reads the mapping of local
    /// indices only.
    /// </summary>
    public static ElasticsearchFieldMappings Remote { get; } = new(null, isRemote: true);

    /// <summary>
    /// Gets a value indicating whether the client could read the mappings.
    /// </summary>
    public bool IsReadable { get; }

    /// <summary>
    /// Gets a value indicating whether the mappings are of an index on a remote cluster, which no privilege lets a client read.
    /// </summary>
    public bool IsRemote { get; }

    /// <summary>
    /// Gets the fields.
    /// </summary>
    public IEnumerable<Field> Fields => _fields.Values;

    /// <summary>
    /// Gets the mappings of fields, from fields that one or more reads gave.
    /// </summary>
    /// <param name="fields">The fields.</param>
    /// <returns>The mappings.</returns>
    public static ElasticsearchFieldMappings From(IEnumerable<Field> fields) => new(fields);

    /// <summary>
    /// Reads the response of <c>GET {index}/_mapping/field/{fields}</c>. Only the type, the similarity and the element type of a
    /// field are read: a type or a value that the connector does not know does not fail the read.
    /// </summary>
    /// <param name="json">The JSON of the response: for each index, the mapping of each field it has, by full name.</param>
    /// <param name="names">The full names of the fields the request asked for.</param>
    /// <returns>The mappings of the fields.</returns>
    /// <exception cref="JsonException">Thrown if the response is not a JSON object.</exception>
    public static ElasticsearchFieldMappings Parse(string json, IReadOnlyCollection<string> names)
    {
        var definitions = names.Distinct(StringComparer.Ordinal).ToDictionary(name => name, _ => new Dictionary<string, Definition>(StringComparer.Ordinal), StringComparer.Ordinal);
        var indices = new List<string>();

        var response = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("The response to the read of the field mappings is not a JSON object.");
        foreach (var index in response)
        {
            indices.Add(index.Key);

            // An index without any of the fields has no mappings.
            if ((index.Value as JsonObject)?["mappings"] is not JsonObject mappings)
            {
                continue;
            }

            foreach (var entry in mappings)
            {
                // A wildcard, which stands for a comma in a name, can give other fields too.
                var name = GetString(entry.Value, "full_name") ?? entry.Key;
                if (!definitions.TryGetValue(name, out var byIndex))
                {
                    continue;
                }

                // The mapping has one entry, under the last part of the name.
                var definition = ((entry.Value as JsonObject)?["mapping"] as JsonObject)?.FirstOrDefault().Value;
                byIndex[index.Key] = new Definition(
                    GetString(definition, "type"),
                    GetString(definition, "similarity"),
                    GetString(definition, "element_type"),
                    GetString(definition, "index") ?? (definition is JsonObject o && o["index"] is JsonValue v && v.TryGetValue(out bool b) ? (b ? "true" : "false") : null));
            }
        }

        return new(definitions.Select(field => new Field(field.Key, field.Value, indices.Where(index => !field.Value.ContainsKey(index)).ToArray())));
    }

    /// <summary>
    /// Gets a field.
    /// </summary>
    /// <param name="name">The full name of the field.</param>
    /// <returns>The field.</returns>
    /// <exception cref="InvalidOperationException">Thrown if the mappings lack the field.</exception>
    public Field GetField(string name)
        => _fields.TryGetValue(name, out var field) ? field : throw new InvalidOperationException($"The field '{name}' was not read.");

    private static string? GetString(JsonNode? node, string name)
        => node is JsonObject @object && @object[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>
    /// A field in the indices of a read: its definition in each index that has it, and the indices that do not have it.
    /// </summary>
    public sealed class Field(string name, IReadOnlyDictionary<string, Definition> definitions, IReadOnlyCollection<string> missingIn)
    {
        /// <summary>
        /// Gets the full name of the field.
        /// </summary>
        public string Name { get; } = name;

        /// <summary>
        /// Gets the definition of the field in each index that has it, by index name.
        /// </summary>
        public IReadOnlyDictionary<string, Definition> Definitions { get; } = definitions;

        /// <summary>
        /// Gets the indices of the read that do not have the field.
        /// </summary>
        public IReadOnlyCollection<string> MissingIn { get; } = missingIn;

        /// <summary>
        /// Gets a value indicating whether every index of the read has the field. A field that some index lacks can come later,
        /// from the dynamic mapping or by hand, with another definition.
        /// </summary>
        public bool IsComplete => Definitions.Count > 0 && MissingIn.Count == 0;
    }

    /// <summary>
    /// The definition of a field in one index, as far as a collection needs it.
    /// </summary>
    public sealed class Definition(string? type, string? similarity, string? elementType, string? index = null)
    {
        /// <summary>
        /// Gets the type of the field.
        /// </summary>
        public string? Type { get; } = type;

        /// <summary>
        /// Gets the similarity of a vector field, which the mapping can leave out.
        /// </summary>
        public string? Similarity { get; } = similarity;

        /// <summary>
        /// Gets the element type of a vector field, which the mapping leaves out for float.
        /// </summary>
        public string? ElementType { get; } = elementType;

        /// <summary>
        /// Gets a value indicating whether a vector field is indexed, which a kNN search needs: the mapping writes
        /// <c>index: false</c> for a field that is not.
        /// </summary>
        public bool IsIndexed { get; } = index != "false";
    }
}
