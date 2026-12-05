// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Collections.Generic;

using Elastic.Clients.Elasticsearch.Mapping;

namespace Elastic.Elasticsearch.VectorData;

/// <summary>
/// The mapping of an index as a collection read it: its top-level fields, or none where the client lacks the privilege
/// view_index_metadata to read it.
/// </summary>
internal sealed class ElasticsearchIndexMapping
{
    private readonly IReadOnlyDictionary<string, IProperty>? _fields;

    /// <summary>
    /// Initializes a new instance of the <see cref="ElasticsearchIndexMapping"/> class for a mapping the client read.
    /// </summary>
    /// <param name="fields">The top-level fields of the mapping, by name.</param>
    public ElasticsearchIndexMapping(IReadOnlyDictionary<string, IProperty> fields)
    {
        _fields = fields;
    }

    private ElasticsearchIndexMapping()
    {
    }

    /// <summary>
    /// Gets the mapping of an index whose mapping the client cannot read.
    /// </summary>
    public static ElasticsearchIndexMapping Unreadable { get; } = new();

    /// <summary>
    /// Gets a value indicating whether the client could read the mapping.
    /// </summary>
    public bool IsReadable => _fields is not null;

    /// <summary>
    /// Gets a top-level field of the mapping.
    /// </summary>
    /// <param name="name">The name of the field.</param>
    /// <returns>The field, or <see langword="null"/> where the mapping has no such field or could not be read.</returns>
    public IProperty? GetField(string name)
        => _fields is not null && _fields.TryGetValue(name, out var field) ? field : null;
}
