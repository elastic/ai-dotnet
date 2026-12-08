// Copyright (c) Microsoft. All rights reserved.

using VectorData.ConformanceTests.Support;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

public class ElasticsearchFixture : VectorStoreFixture
{
    public override TestStore TestStore => ElasticsearchTestStore.Instance;
}
