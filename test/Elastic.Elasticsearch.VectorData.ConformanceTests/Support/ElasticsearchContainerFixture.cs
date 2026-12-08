// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Xunit;

[assembly: AssemblyFixture(typeof(ElasticsearchContainerFixture))]

namespace Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

// Removes the container of the test store at the end of the run: the test store keeps it from its first start, also when it
// stops between two test classes.
public sealed class ElasticsearchContainerFixture : IAsyncDisposable
{
    public ValueTask DisposeAsync() => ElasticsearchTestStore.Instance.DisposeContainerAsync();
}
