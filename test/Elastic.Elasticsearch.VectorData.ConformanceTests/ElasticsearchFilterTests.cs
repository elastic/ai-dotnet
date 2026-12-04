// Copyright (c) Microsoft. All rights reserved.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using VectorData.ConformanceTests;
using VectorData.ConformanceTests.Support;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

public class ElasticsearchFilterTests(ElasticsearchFilterTests.Fixture fixture)
    : FilterTests<string>(fixture), IClassFixture<ElasticsearchFilterTests.Fixture>
{
    // r => false is no record, as r => true is every record: in a search, and as the query of GetAsync.
    [Fact]
    public async Task False()
    {
        await TestFilterAsync(r => false, r => false, expectZeroResults: true);

        Assert.Empty(await fixture.Collection.GetAsync(r => false, top: 10, cancellationToken: TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken));
    }

    // A captured false, which the preprocessor turns into a constant.
    [Fact]
    public Task Captured_false_within_Or()
    {
        var all = false;

        return TestFilterAsync(r => all || r.Int == 8, r => all || (int)r["Int"]! == 8);
    }

    public new class Fixture : FilterTests<string>.Fixture
    {
        public override TestStore TestStore => ElasticsearchTestStore.Instance;
    }
}
