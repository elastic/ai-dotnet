// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Text.Json.Nodes;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.QueryDsl;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

// Counts the searches the collection sends to Elasticsearch, also when they run at once.
internal sealed class CountingElasticsearchClient(ElasticsearchClient client, bool ownsClient = false) : MockableElasticsearchClient(client, ownsClient)
{
    private int _searches;

    public int Searches => Volatile.Read(ref _searches);

    public override Task<IReadOnlyCollection<Hit<JsonObject>>> SearchAsync(
        IndexName indexName, Query query, ICollection<SortOptions>? sort, Fields? sourceExcludes, int? from, int? size, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _searches);
        return base.SearchAsync(indexName, query, sort, sourceExcludes, from, size, cancellationToken);
    }

    public override Task<IReadOnlyCollection<Hit<JsonObject>>> HybridSearchAsync(
        IndexName indexName, KnnRetriever knn, Query query, Fields? sourceExcludes, int? from, int? size, int rankWindowSize, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _searches);
        return base.HybridSearchAsync(indexName, knn, query, sourceExcludes, from, size, rankWindowSize, cancellationToken);
    }
}
