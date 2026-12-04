// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using VectorData.ConformanceTests.ModelTests;
using VectorData.ConformanceTests.Support;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.ModelTests;

public class ElasticsearchNoVectorModelTests(ElasticsearchNoVectorModelTests.Fixture fixture)
    : NoVectorModelTests<string>(fixture), IClassFixture<ElasticsearchNoVectorModelTests.Fixture>
{
    public new class Fixture : NoVectorModelTests<string>.Fixture
    {
        public override TestStore TestStore => ElasticsearchTestStore.Instance;
    }
}
