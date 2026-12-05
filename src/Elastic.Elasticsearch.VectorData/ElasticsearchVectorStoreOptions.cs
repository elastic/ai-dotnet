// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Microsoft.Extensions.AI;

namespace Elastic.Elasticsearch.VectorData;

/// <summary>
/// Options when creating a <see cref="ElasticsearchVectorStore" />.
/// </summary>
public sealed class ElasticsearchVectorStoreOptions
{
    internal static readonly ElasticsearchVectorStoreOptions Default = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ElasticsearchVectorStoreOptions"/> class.
    /// </summary>
    public ElasticsearchVectorStoreOptions()
    {
    }

    internal ElasticsearchVectorStoreOptions(ElasticsearchVectorStoreOptions? source)
    {
        EmbeddingGenerator = source?.EmbeddingGenerator;
        SemanticKernelConnectorCompatibility = source?.SemanticKernelConnectorCompatibility ?? false;
    }

    /// <summary>
    /// Gets or sets the default embedding generator to use when generating vectors embeddings with this vector store.
    /// </summary>
    public IEmbeddingGenerator? EmbeddingGenerator { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the collections of this vector store behave as <c>Elastic.SemanticKernel.Connectors.Elasticsearch</c>
    /// 0.3.1 did, instead of as <c>Microsoft.Extensions.VectorData</c> defines it. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With <see langword="true"/>: a vector search returns the Elasticsearch <c>_score</c> without reading the mapping of the
    /// index, and a score threshold keeps the records whose <c>_score</c> is at least it; a dynamic collection returns the key
    /// of a record as a <see cref="string"/>, also where it is not a value of the key type; an index kind or a distance
    /// function that Elasticsearch does not support throws <see cref="System.InvalidOperationException"/> when the index is
    /// created; a new index for <c>DotProductSimilarity</c> uses the similarity <c>dot_product</c>; a vector property without a
    /// distance function gets <c>int8_hnsw</c>, whatever its index kind; and a <see cref="decimal"/> data property is a
    /// <c>keyword</c> in a new index, and a filter compares a <see cref="decimal"/> as 0.3.1 did: an equality or <c>Contains</c>
    /// throws <see cref="System.NotSupportedException"/>, and an ordering compares the text of a <c>keyword</c> field.
    /// </para>
    /// <para>
    /// Also with <see langword="true"/>, what 0.3.1 refused or got wrong keeps working: the filters <c>r => true</c> and
    /// <c>r => false</c>, on dates, times and <see cref="System.Guid"/>, and <c>Any</c> with <c>Contains</c>; a distance function
    /// without an index kind; the distance functions <c>CosineDistance</c>, <c>NegativeDotProductSimilarity</c> and
    /// <c>EuclideanSquaredDistance</c>; and a search that asks for more than 10 records.
    /// </para>
    /// </remarks>
    public bool SemanticKernelConnectorCompatibility { get; set; }
}
