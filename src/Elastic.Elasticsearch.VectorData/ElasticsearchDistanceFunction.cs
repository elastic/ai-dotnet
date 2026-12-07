// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;

using Elastic.Clients.Elasticsearch.Mapping;

using Microsoft.Extensions.VectorData;
using Microsoft.Extensions.VectorData.ProviderServices;

namespace Elastic.Elasticsearch.VectorData;

/// <summary>
/// A distance function of a vector property as Elasticsearch supports it: the similarity a new index gets for it, its value for
/// a hit, and whether a lower value is better.
/// </summary>
internal sealed class ElasticsearchDistanceFunction
{
    // The name of the similarity max_inner_product, which a vector property can set as its distance function.
    private const string MaxInnerProduct = "max_inner_product";

    private readonly Func<double, double> _fromSimilarityValue;
    private readonly bool _lowerIsBetter;

    private ElasticsearchDistanceFunction(DenseVectorSimilarity similarity, Func<double, double> fromSimilarityValue, bool lowerIsBetter)
    {
        Similarity = similarity;
        _fromSimilarityValue = fromSimilarityValue;
        _lowerIsBetter = lowerIsBetter;
    }

    /// <summary>
    /// Gets the similarity a new index gets for the function.
    /// </summary>
    public DenseVectorSimilarity Similarity { get; }

    /// <summary>
    /// Gets the distance function of the vector property, which is <c>CosineSimilarity</c> where the property sets none.
    /// </summary>
    /// <param name="vectorProperty">The vector property.</param>
    /// <param name="semanticKernelConnectorCompatibility">
    /// Whether to choose as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did: <c>dot_product</c> for
    /// <c>DotProductSimilarity</c>, and <see cref="InvalidOperationException"/> for a distance function Elasticsearch does not
    /// support.
    /// </param>
    /// <returns>The distance function.</returns>
    /// <exception cref="NotSupportedException">Thrown if Elasticsearch has no similarity for the distance function.</exception>
    public static ElasticsearchDistanceFunction Get(VectorPropertyModel vectorProperty, bool semanticKernelConnectorCompatibility = false)
        => vectorProperty.DistanceFunction switch
        {
            null or DistanceFunction.CosineSimilarity
                => new(DenseVectorSimilarity.Cosine, value => value, lowerIsBetter: false),
            DistanceFunction.CosineDistance
                => new(DenseVectorSimilarity.Cosine, value => 1 - value, lowerIsBetter: true),

            // dot_product takes unit-length vectors only; max_inner_product takes any vector.
            DistanceFunction.DotProductSimilarity
                => new(
                    semanticKernelConnectorCompatibility ? DenseVectorSimilarity.DotProduct : DenseVectorSimilarity.MaxInnerProduct,
                    value => value,
                    lowerIsBetter: false),
            DistanceFunction.NegativeDotProductSimilarity
                => new(DenseVectorSimilarity.MaxInnerProduct, value => -value, lowerIsBetter: true),
            MaxInnerProduct
                => new(DenseVectorSimilarity.MaxInnerProduct, value => value, lowerIsBetter: false),

            DistanceFunction.EuclideanDistance
                => new(DenseVectorSimilarity.L2Norm, Math.Sqrt, lowerIsBetter: true),
            DistanceFunction.EuclideanSquaredDistance
                => new(DenseVectorSimilarity.L2Norm, value => value, lowerIsBetter: true),

            _ => throw ElasticsearchCollectionCreateMapping.NotSupported(
                $"Distance function '{vectorProperty.DistanceFunction}' for '{vectorProperty.ModelName}' is not supported by the Elasticsearch VectorStore.",
                semanticKernelConnectorCompatibility)
        };

    /// <summary>
    /// Gets the value of the function for a hit, from the Elasticsearch <c>_score</c>, which Elasticsearch derives from the
    /// similarity the connector creates the index with for the function, so that a higher score is better.
    /// </summary>
    /// <param name="score">The <c>_score</c> of the hit.</param>
    /// <returns>The value of the function.</returns>
    public double? Score(double? score)
    {
        if (score is not { } s)
        {
            return null;
        }

        // https://www.elastic.co/docs/reference/elasticsearch/mapping-reference/dense-vector#dense-vector-similarity
        var value = Similarity switch
        {
            // _score = (1 + similarity) / 2: the cosine, or the dot product of unit-length vectors.
            DenseVectorSimilarity.Cosine or DenseVectorSimilarity.DotProduct => (2 * s) - 1,

            // _score = 1 / (1 + distance²): the squared distance.
            DenseVectorSimilarity.L2Norm => Math.Max(0, (1 / s) - 1),

            // _score = 1 / (1 - dot) for a negative dot product, dot + 1 otherwise: the dot product.
            DenseVectorSimilarity.MaxInnerProduct => s >= 1 ? s - 1 : 1 - (1 / s),

            _ => s
        };

        return _fromSimilarityValue(value);
    }

    /// <summary>
    /// Gets the value of the function for a stored vector, computed in double from the vector and the query, without the
    /// precision the float <c>_score</c> loses close to the query, nor the approximation of a quantized index.
    /// </summary>
    /// <param name="query">The vector of the query.</param>
    /// <param name="stored">The vector of the record, as the document stores it.</param>
    /// <returns>The value of the function.</returns>
    public double Exact(IReadOnlyList<float> query, IReadOnlyList<double> stored)
    {
        double dot = 0, queryLength = 0, storedLength = 0, squaredDistance = 0;
        for (var i = 0; i < query.Count; i++)
        {
            dot += query[i] * stored[i];
            queryLength += (double)query[i] * query[i];
            storedLength += stored[i] * stored[i];
            squaredDistance += (query[i] - stored[i]) * (query[i] - stored[i]);
        }

        var value = Similarity switch
        {
            DenseVectorSimilarity.Cosine => dot / Math.Sqrt(queryLength * storedLength),
            DenseVectorSimilarity.L2Norm => squaredDistance,
            _ => dot
        };

        return _fromSimilarityValue(value);
    }

    /// <summary>
    /// Sorts values of the function from the best: the lowest for a distance, and the highest for a similarity.
    /// </summary>
    /// <param name="value">The value of the function.</param>
    /// <returns>The key that sorts the values from the best.</returns>
    public double BestFirst(double value) => _lowerIsBetter ? value : -value;

    /// <summary>
    /// Gets whether a value of the function meets a score threshold: at most the threshold for a distance, and at least it for a
    /// similarity.
    /// </summary>
    /// <param name="value">The value of the function.</param>
    /// <param name="threshold">The threshold.</param>
    /// <returns>Whether the value meets the threshold.</returns>
    public bool MeetsThreshold(double value, double threshold)
        => _lowerIsBetter ? value <= threshold : value >= threshold;
}
