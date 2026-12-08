// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Microsoft.Extensions.VectorData;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

// A record whose vector property has DotProductSimilarity, for an index Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1
// created with dot_product, or one this version creates with max_inner_product.
public sealed class DotProductRecord
{
    [VectorStoreKey]
    public string Key { get; set; } = "";

    [VectorStoreVector(4, DistanceFunction = DistanceFunction.DotProductSimilarity, IndexKind = IndexKind.Flat)]
    public ReadOnlyMemory<float> Vector { get; set; }
}
