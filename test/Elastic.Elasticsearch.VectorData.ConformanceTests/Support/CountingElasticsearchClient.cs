// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Text.Json.Nodes;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.QueryDsl;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

// Counts the reads of the mapping and the searches the collection sends to Elasticsearch, also when they run at once. A test
// client that answers the read its own way overrides ReadFieldMappingsAsync.
internal class CountingElasticsearchClient(ElasticsearchClient client, bool ownsClient = false) : MockableElasticsearchClient(client, ownsClient)
{
    private int _reads;
    private int _searches;

    public int Reads => Volatile.Read(ref _reads);

    public int Searches => Volatile.Read(ref _searches);

    public sealed override Task<string> GetFieldMappingsAsync(string indexName, IEnumerable<string> fieldNames, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _reads);
        return ReadFieldMappingsAsync(indexName, fieldNames, cancellationToken);
    }

    // The read of the mapping of Elasticsearch, which a test client can replace.
    protected virtual Task<string> ReadFieldMappingsAsync(string indexName, IEnumerable<string> fieldNames, CancellationToken cancellationToken)
        => base.GetFieldMappingsAsync(indexName, fieldNames, cancellationToken);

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
