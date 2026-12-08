// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using VectorData.ConformanceTests.Support;
using VectorData.ConformanceTests.TypeTests;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.TypeTests;

public class ElasticsearchDataTypeTests(ElasticsearchDataTypeTests.Fixture fixture)
    : DataTypeTests<string, DataTypeTests<string>.DefaultRecord>(fixture), IClassFixture<ElasticsearchDataTypeTests.Fixture>
{
    // A term query on an array field matches any element, not the whole array.
    [Fact]
    public override Task String_array()
        => Test<string[]>(
            "StringArray",
            ["foo", "bar"],
            ["foo", "baz"],
            isFilterable: false);

    public new class Fixture : DataTypeTests<string, DefaultRecord>.Fixture
    {
        public override TestStore TestStore => ElasticsearchTestStore.Instance;
    }
}
