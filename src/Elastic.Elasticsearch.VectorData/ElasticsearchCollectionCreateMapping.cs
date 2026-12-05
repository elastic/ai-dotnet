// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;

using Elastic.Clients.Elasticsearch.Mapping;

using Microsoft.Extensions.VectorData;
using Microsoft.Extensions.VectorData.ProviderServices;

namespace Elastic.Elasticsearch.VectorData;

/// <summary>
/// Contains mapping helpers to use when creating an Elasticsearch vector collection.
/// </summary>
internal static class ElasticsearchCollectionCreateMapping
{
    /// <summary>
    /// TBC
    /// </summary>
    /// <param name="model"></param>
    /// <param name="semanticKernelConnectorCompatibility">Whether to create the index as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did.</param>
    /// <returns></returns>
    public static Properties BuildPropertyMappings(
        CollectionModel model,
        bool semanticKernelConnectorCompatibility = false)
    {
        var propertyMappings = new Properties();

        var vectorProperties = model.VectorProperties;
        foreach (var property in vectorProperties)
        {
            propertyMappings.Add(property.StorageName,
                new DenseVectorProperty
                {
                    Dims = property.Dimensions,
                    Index = true,
                    Similarity = GetSimilarityFunction(property, semanticKernelConnectorCompatibility),
                    IndexOptions = new DenseVectorIndexOptions(GetIndexKind(property, semanticKernelConnectorCompatibility))
                });
        }

        var dataProperties = model.DataProperties;
        foreach (var property in dataProperties)
        {
            if (property.IsFullTextIndexed)
            {
                propertyMappings.Add(property.StorageName, new TextProperty());
            }
            else if (property.IsIndexed)
            {
                IProperty? mapping = (Nullable.GetUnderlyingType(property.Type) ?? property.Type) switch
                {
                    { } t when t == typeof(string) => new KeywordProperty(),
                    { } t when t == typeof(bool) => new BooleanProperty(),
                    { } t when t == typeof(byte) => new ByteNumberProperty(),
                    { } t when t == typeof(sbyte) => new ByteNumberProperty(),
                    { } t when t == typeof(ushort) => new ShortNumberProperty(),
                    { } t when t == typeof(short) => new ShortNumberProperty(),
                    { } t when t == typeof(int) => new IntegerNumberProperty(),
                    { } t when t == typeof(uint) => new IntegerNumberProperty(),
                    { } t when t == typeof(long) => new LongNumberProperty(),
                    { } t when t == typeof(ulong) => new UnsignedLongNumberProperty(),
                    { } t when t == typeof(double) => new DoubleNumberProperty(),
                    { } t when t == typeof(float) => new FloatNumberProperty(),
                    // A number, so that 8.5 and 8.50 are equal and the comparisons are numeric; 0.3.1 indexed the text.
                    { } t when t == typeof(decimal) && !semanticKernelConnectorCompatibility => new DoubleNumberProperty(),
                    { } t when t == typeof(DateTime) => new DateProperty(),
                    { } t when t == typeof(DateTimeOffset) => new DateProperty(),
                    _ => new KeywordProperty()
                };

                propertyMappings.Add(property.StorageName, mapping);
            }
            else
            {
                propertyMappings.Add(property.StorageName, new KeywordProperty { Index = false });
            }
        }

        return propertyMappings;
    }

    /// <summary>
    /// Get the configured Elasticsearch index kind from the given <paramref name="vectorProperty" />.
    /// If none is configured, the default is <c>int8_hnsw</c>.
    /// </summary>
    /// <param name="vectorProperty">The vector property definition.</param>
    /// <param name="semanticKernelConnectorCompatibility">
    /// Whether to choose as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did: <c>int8_hnsw</c> without a distance
    /// function, and <see cref="InvalidOperationException"/> for an index kind Elasticsearch does not support.
    /// </param>
    /// <returns>The chosen Elasticsearch index kind.</returns>
    /// <exception cref="NotSupportedException">Thrown if an index kind is chosen that isn't supported by Elasticsearch.</exception>
    private static DenseVectorIndexOptionsType GetIndexKind(VectorPropertyModel vectorProperty, bool semanticKernelConnectorCompatibility)
    {
        const string int8HnswIndexKind = "int8_hnsw";
        const string int4HnswIndexKind = "int4_hnsw";
        const string bbqHnswIndexKind  = "bbq_hnsw";
        const string int8FlatIndexKind = "int8_flat";
        const string int4FlatIndexKind = "int4_flat";
        const string bbqFlatIndexKind  = "bbq_flat";

        if (vectorProperty.IndexKind is null || (semanticKernelConnectorCompatibility && vectorProperty.DistanceFunction is null))
        {
            return DenseVectorIndexOptionsType.Int8Hnsw;
        }

        return vectorProperty.IndexKind switch
        {
            IndexKind.Hnsw => DenseVectorIndexOptionsType.Hnsw,
            int8HnswIndexKind => DenseVectorIndexOptionsType.Int8Hnsw,
            int4HnswIndexKind => DenseVectorIndexOptionsType.Int4Hnsw,
            bbqHnswIndexKind => DenseVectorIndexOptionsType.BbqHnsw,
            IndexKind.Flat => DenseVectorIndexOptionsType.Flat,
            int8FlatIndexKind => DenseVectorIndexOptionsType.Int8Flat,
            int4FlatIndexKind => DenseVectorIndexOptionsType.Int4Flat,
            bbqFlatIndexKind => DenseVectorIndexOptionsType.BbqFlat,
            _ => throw NotSupported($"Index kind '{vectorProperty.IndexKind}' for '{vectorProperty.ModelName}' is not supported by the Elasticsearch VectorStore.", semanticKernelConnectorCompatibility)
        };
    }

    /// <summary>
    /// Get the configured Elasticsearch distance function from the given <paramref name="vectorProperty" />.
    /// If none is configured, the default is <c>cosine</c>.
    /// </summary>
    /// <param name="vectorProperty">The vector property definition.</param>
    /// <param name="semanticKernelConnectorCompatibility">
    /// Whether to choose as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did: <c>dot_product</c> for
    /// <c>DotProductSimilarity</c>, and <see cref="InvalidOperationException"/> for a distance function Elasticsearch does not
    /// support.
    /// </param>
    /// <returns>The chosen Elasticsearch distance function.</returns>
    /// <exception cref="NotSupportedException">
    /// Thrown if a distance function is chosen that isn't supported by Elasticsearch.
    /// </exception>
    public static DenseVectorSimilarity GetSimilarityFunction(VectorPropertyModel vectorProperty, bool semanticKernelConnectorCompatibility = false)
    {
        const string maxInnerProductSimilarity = "max_inner_product";

        if (vectorProperty.DistanceFunction is null)
        {
            return DenseVectorSimilarity.Cosine;
        }

        return vectorProperty.DistanceFunction switch
        {
            DistanceFunction.CosineSimilarity => DenseVectorSimilarity.Cosine,
            DistanceFunction.CosineDistance => DenseVectorSimilarity.Cosine,
            // dot_product takes unit-length vectors only; max_inner_product takes any vector.
            DistanceFunction.DotProductSimilarity => semanticKernelConnectorCompatibility ? DenseVectorSimilarity.DotProduct : DenseVectorSimilarity.MaxInnerProduct,
            DistanceFunction.NegativeDotProductSimilarity => DenseVectorSimilarity.MaxInnerProduct,
            DistanceFunction.EuclideanDistance => DenseVectorSimilarity.L2Norm,
            DistanceFunction.EuclideanSquaredDistance => DenseVectorSimilarity.L2Norm,
            maxInnerProductSimilarity => DenseVectorSimilarity.MaxInnerProduct,
            _ => throw NotSupported($"Distance function '{vectorProperty.DistanceFunction}' for '{vectorProperty.ModelName}' is not supported by the Elasticsearch VectorStore.", semanticKernelConnectorCompatibility)
        };
    }

    // InvalidOperationException, as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 threw, or NotSupportedException.
    private static Exception NotSupported(string message, bool semanticKernelConnectorCompatibility)
        => semanticKernelConnectorCompatibility ? new InvalidOperationException(message) : new NotSupportedException(message);

    /// <summary>
    /// Gets the score of a vector search hit as the value of the distance function of the vector property, from the
    /// Elasticsearch <c>_score</c>, which Elasticsearch derives from the similarity of the index so that a higher score is
    /// better.
    /// </summary>
    /// <param name="vectorProperty">The vector property the search ran on.</param>
    /// <param name="similarity">The similarity of the field in the index.</param>
    /// <param name="score">The <c>_score</c> of the hit.</param>
    /// <returns>The value of the distance function.</returns>
    public static double? GetDistanceFunctionScore(VectorPropertyModel vectorProperty, DenseVectorSimilarity similarity, double? score)
    {
        if (score is not { } s)
        {
            return null;
        }

        // https://www.elastic.co/docs/reference/elasticsearch/mapping-reference/dense-vector#dense-vector-similarity
        var value = similarity switch
        {
            // _score = (1 + similarity) / 2: the cosine, or the dot product of unit-length vectors.
            DenseVectorSimilarity.Cosine or DenseVectorSimilarity.DotProduct => (2 * s) - 1,

            // _score = 1 / (1 + distance²): the squared distance.
            DenseVectorSimilarity.L2Norm => Math.Max(0, (1 / s) - 1),

            // _score = 1 / (1 - dot) for a negative dot product, dot + 1 otherwise: the dot product.
            DenseVectorSimilarity.MaxInnerProduct => s >= 1 ? s - 1 : 1 - (1 / s),

            _ => s
        };

        return vectorProperty.DistanceFunction switch
        {
            DistanceFunction.CosineDistance => 1 - value,
            DistanceFunction.NegativeDotProductSimilarity => -value,
            DistanceFunction.EuclideanDistance => Math.Sqrt(value),
            _ => value
        };
    }

    /// <summary>
    /// Throws when the similarity of the index is not one the distance function of the vector property can score: the cosine
    /// functions take cosine and dot_product, whose vectors are unit-length; the dot product functions take dot_product and
    /// max_inner_product; the Euclidean functions take l2_norm. A distance function Elasticsearch has no similarity for throws
    /// <see cref="NotSupportedException"/>, also on an index that exists.
    /// </summary>
    /// <param name="indexName">The name of the index.</param>
    /// <param name="vectorProperty">The vector property the search runs on.</param>
    /// <param name="similarity">The similarity of the field in the index.</param>
    /// <exception cref="InvalidOperationException">Thrown if the distance function cannot score the similarity.</exception>
    /// <exception cref="NotSupportedException">Thrown if Elasticsearch has no similarity for the distance function.</exception>
    public static void EnsureDistanceFunctionScoresSimilarity(string indexName, VectorPropertyModel vectorProperty, DenseVectorSimilarity similarity)
    {
        const string maxInnerProductSimilarity = "max_inner_product";

        // The similarity the connector creates for the function, or NotSupportedException.
        _ = GetSimilarityFunction(vectorProperty);

        var takes = vectorProperty.DistanceFunction switch
        {
            null or DistanceFunction.CosineSimilarity or DistanceFunction.CosineDistance
                => similarity is DenseVectorSimilarity.Cosine or DenseVectorSimilarity.DotProduct,
            DistanceFunction.DotProductSimilarity or DistanceFunction.NegativeDotProductSimilarity or maxInnerProductSimilarity
                => similarity is DenseVectorSimilarity.DotProduct or DenseVectorSimilarity.MaxInnerProduct,
            DistanceFunction.EuclideanDistance or DistanceFunction.EuclideanSquaredDistance
                => similarity is DenseVectorSimilarity.L2Norm,
            _ => false
        };

        if (takes)
        {
            return;
        }

        var name = similarity switch
        {
            DenseVectorSimilarity.Cosine => "cosine",
            DenseVectorSimilarity.DotProduct => "dot_product",
            DenseVectorSimilarity.L2Norm => "l2_norm",
            DenseVectorSimilarity.MaxInnerProduct => "max_inner_product",
            _ => similarity.ToString()
        };

        throw new InvalidOperationException(
            $"The index '{indexName}' has the similarity '{name}' for '{vectorProperty.StorageName}', which the distance function " +
            $"'{vectorProperty.DistanceFunction ?? DistanceFunction.CosineSimilarity}' of '{vectorProperty.ModelName}' cannot score. Set a distance function " +
            "that scores the similarity, or set SemanticKernelConnectorCompatibility to get the Elasticsearch _score.");
    }
}
