// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Text.Json.Nodes;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.Mapping;
using Elastic.Clients.Elasticsearch.QueryDsl;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

// Counts the reads of the mapping and the searches the collection sends to Elasticsearch.
internal sealed class CountingElasticsearchClient(ElasticsearchClient client, bool ownsClient = false) : MockableElasticsearchClient(client, ownsClient)
{
    public int Reads { get; private set; }

    public int Searches { get; private set; }

    public override Task<IReadOnlyDictionary<string, IProperty>> GetMappingPropertiesAsync(IndexName indexName, CancellationToken cancellationToken = default)
    {
        Reads++;
        return base.GetMappingPropertiesAsync(indexName, cancellationToken);
    }

    public override Task<IReadOnlyCollection<Hit<JsonObject>>> SearchAsync(
        IndexName indexName, Query query, ICollection<SortOptions>? sort, Fields? sourceExcludes, int? from, int? size, CancellationToken cancellationToken = default)
    {
        Searches++;
        return base.SearchAsync(indexName, query, sort, sourceExcludes, from, size, cancellationToken);
    }

    public override Task<IReadOnlyCollection<Hit<JsonObject>>> HybridSearchAsync(
        IndexName indexName, KnnRetriever knn, Query query, Fields? sourceExcludes, int? from, int? size, int rankWindowSize, CancellationToken cancellationToken = default)
    {
        Searches++;
        return base.HybridSearchAsync(indexName, knn, query, sourceExcludes, from, size, rankWindowSize, cancellationToken);
    }
}
