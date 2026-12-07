// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Linq;

using Elastic.Clients.Elasticsearch.Mapping;

using Microsoft.Extensions.VectorData;
using Microsoft.Extensions.VectorData.ProviderServices;

namespace Elastic.Elasticsearch.VectorData;

/// <summary>
/// A distance function of a vector property as Elasticsearch supports it: the similarity a new index gets for it, the
/// similarities of an index it can score, its value for a hit, and whether a lower value is better.
/// </summary>
internal sealed class ElasticsearchDistanceFunction
{
    // The names Elasticsearch gives the element types of a vector in a mapping, which leaves out float.
    private const string Float = "float";
    private const string Bfloat16 = "bfloat16";
    private const string Byte = "byte";

    // The names Elasticsearch gives the similarities in a mapping.
    private const string Cosine = "cosine";
    private const string DotProduct = "dot_product";
    private const string L2Norm = "l2_norm";
    private const string MaxInnerProduct = "max_inner_product";

    // The cosine functions take the similarities whose vectors are unit-length; the dot product functions take dot_product
    // and max_inner_product; the Euclidean functions take l2_norm.
    private static readonly string[] CosineSimilarities = [Cosine, DotProduct];
    private static readonly string[] DotProductSimilarities = [DotProduct, MaxInnerProduct];
    private static readonly string[] EuclideanSimilarities = [L2Norm];

    private readonly string _name;
    private readonly string[] _scoredSimilarities;
    private readonly Func<double, double> _fromSimilarityValue;
    private readonly bool _lowerIsBetter;

    private ElasticsearchDistanceFunction(
        string name,
        DenseVectorSimilarity similarity,
        string[] scoredSimilarities,
        Func<double, double> fromSimilarityValue,
        bool lowerIsBetter)
    {
        _name = name;
        Similarity = similarity;
        _scoredSimilarities = scoredSimilarities;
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
                => new(DistanceFunction.CosineSimilarity, DenseVectorSimilarity.Cosine, CosineSimilarities, value => value, lowerIsBetter: false),
            DistanceFunction.CosineDistance
                => new(DistanceFunction.CosineDistance, DenseVectorSimilarity.Cosine, CosineSimilarities, value => 1 - value, lowerIsBetter: true),

            // dot_product takes unit-length vectors only; max_inner_product takes any vector.
            DistanceFunction.DotProductSimilarity
                => new(
                    DistanceFunction.DotProductSimilarity,
                    semanticKernelConnectorCompatibility ? DenseVectorSimilarity.DotProduct : DenseVectorSimilarity.MaxInnerProduct,
                    DotProductSimilarities,
                    value => value,
                    lowerIsBetter: false),
            DistanceFunction.NegativeDotProductSimilarity
                => new(DistanceFunction.NegativeDotProductSimilarity, DenseVectorSimilarity.MaxInnerProduct, DotProductSimilarities, value => -value, lowerIsBetter: true),
            MaxInnerProduct
                => new(MaxInnerProduct, DenseVectorSimilarity.MaxInnerProduct, DotProductSimilarities, value => value, lowerIsBetter: false),

            DistanceFunction.EuclideanDistance
                => new(DistanceFunction.EuclideanDistance, DenseVectorSimilarity.L2Norm, EuclideanSimilarities, Math.Sqrt, lowerIsBetter: true),
            DistanceFunction.EuclideanSquaredDistance
                => new(DistanceFunction.EuclideanSquaredDistance, DenseVectorSimilarity.L2Norm, EuclideanSimilarities, value => value, lowerIsBetter: true),

            _ => throw ElasticsearchCollectionCreateMapping.NotSupported(
                $"Distance function '{vectorProperty.DistanceFunction}' for '{vectorProperty.ModelName}' is not supported by the Elasticsearch VectorStore.",
                semanticKernelConnectorCompatibility)
        };

    /// <summary>
    /// Throws when the function cannot score the similarity of the index, which an index created by hand, or before the model
    /// changed, can have.
    /// </summary>
    /// <param name="indexName">The name of the index.</param>
    /// <param name="vectorProperty">The vector property the search runs on.</param>
    /// <param name="similarity">The name of the similarity of the field in the index, which can be one the connector does not know.</param>
    /// <param name="elementType">The element type of the field in the index, or <see langword="null"/> for float.</param>
    /// <exception cref="InvalidOperationException">Thrown if the function cannot score the similarity or the element type.</exception>
    public void EnsureScores(string indexName, VectorPropertyModel vectorProperty, string similarity, string? elementType)
    {
        // bfloat16 stores floats with less precision, and byte takes the formulas of float, except for dot_product, which
        // Elasticsearch scales by the dimensions: 0.5 + dot product / (32768 * dimensions). Bit vectors score by their Hamming
        // distance.
        var element = elementType ?? Float;
        if (element is not (Float or Bfloat16 or Byte) || (element == Byte && similarity == DotProduct))
        {
            throw new InvalidOperationException(
                $"The index '{indexName}' has the element type '{element}' with the similarity '{similarity}' for " +
                $"'{vectorProperty.StorageName}', whose score the distance function '{_name}' of '{vectorProperty.ModelName}' " +
                "cannot take. Set SemanticKernelConnectorCompatibility to get the Elasticsearch _score.");
        }

        if (_scoredSimilarities.Contains(similarity, StringComparer.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException(
            $"The index '{indexName}' has the similarity '{similarity}' for '{vectorProperty.StorageName}', which the distance function " +
            $"'{_name}' of '{vectorProperty.ModelName}' cannot score. Set a distance function " +
            "that scores the similarity, or set SemanticKernelConnectorCompatibility to get the Elasticsearch _score.");
    }

    /// <summary>
    /// Gets the value of the function for a hit, from the Elasticsearch <c>_score</c>, which Elasticsearch derives from the
    /// similarity of the index so that a higher score is better.
    /// </summary>
    /// <param name="similarity">The name of the similarity of the field in the index, one that <see cref="EnsureScores"/> takes.</param>
    /// <param name="score">The <c>_score</c> of the hit.</param>
    /// <returns>The value of the function.</returns>
    public double? Score(string similarity, double? score)
    {
        if (score is not { } s)
        {
            return null;
        }

        // https://www.elastic.co/docs/reference/elasticsearch/mapping-reference/dense-vector#dense-vector-similarity
        var value = similarity switch
        {
            // _score = (1 + similarity) / 2: the cosine, or the dot product of unit-length vectors.
            Cosine or DotProduct => (2 * s) - 1,

            // _score = 1 / (1 + distance²): the squared distance.
            L2Norm => Math.Max(0, (1 / s) - 1),

            // _score = 1 / (1 - dot) for a negative dot product, dot + 1 otherwise: the dot product.
            MaxInnerProduct => s >= 1 ? s - 1 : 1 - (1 / s),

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

        var value = ReferenceEquals(_scoredSimilarities, CosineSimilarities) ? dot / Math.Sqrt(queryLength * storedLength)
            : ReferenceEquals(_scoredSimilarities, EuclideanSimilarities) ? squaredDistance
            : dot;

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
