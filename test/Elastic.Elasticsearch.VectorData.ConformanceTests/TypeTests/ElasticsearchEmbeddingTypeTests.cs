// Copyright (c) Microsoft. All rights reserved.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using VectorData.ConformanceTests.Support;
using VectorData.ConformanceTests.TypeTests;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.TypeTests;

public class ElasticsearchEmbeddingTypeTests(ElasticsearchEmbeddingTypeTests.Fixture fixture)
    : EmbeddingTypeTests<string>(fixture), IClassFixture<ElasticsearchEmbeddingTypeTests.Fixture>
{
    public new class Fixture : EmbeddingTypeTests<string>.Fixture
    {
        public override TestStore TestStore => ElasticsearchTestStore.Instance;
    }
}
