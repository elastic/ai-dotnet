// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using VectorData.ConformanceTests;
using VectorData.ConformanceTests.Support;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

public class ElasticsearchDistanceFunctionTests(ElasticsearchDistanceFunctionTests.Fixture fixture)
    : DistanceFunctionTests<string>(fixture), IClassFixture<ElasticsearchDistanceFunctionTests.Fixture>
{
    // Elasticsearch takes dot_product only for unit-length vectors, and the test vectors are not.
    public override Task DotProductSimilarity() => Assert.ThrowsAsync<VectorStoreException>(base.DotProductSimilarity);

    // Elasticsearch has no similarity for these functions on float vectors.
    public override Task ManhattanDistance() => Assert.ThrowsAsync<NotSupportedException>(base.ManhattanDistance);

    public override Task HammingDistance() => Assert.ThrowsAsync<NotSupportedException>(base.HammingDistance);

    public new class Fixture : DistanceFunctionTests<string>.Fixture
    {
        public override TestStore TestStore => ElasticsearchTestStore.Instance;

        // The scores are the Elasticsearch _score, not the value of the distance function (#28).
        public override bool AssertScores => false;
    }
}
