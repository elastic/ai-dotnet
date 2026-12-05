// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using VectorData.ConformanceTests.Support;
using VectorData.ConformanceTests.TypeTests;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.TypeTests;

public class ElasticsearchKeyTypeTests(ElasticsearchKeyTypeTests.Fixture fixture)
    : KeyTypeTests(fixture), IClassFixture<ElasticsearchKeyTypeTests.Fixture>
{
    [Fact]
    public virtual Task String_key() => Test("foo", "bar");

    [Fact]
    public virtual Task Long_key() => Test(42L);

    public new class Fixture : KeyTypeTests.Fixture
    {
        public override TestStore TestStore => ElasticsearchTestStore.Instance;
    }
}
