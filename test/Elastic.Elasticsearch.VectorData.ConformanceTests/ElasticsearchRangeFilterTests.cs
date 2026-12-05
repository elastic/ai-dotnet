// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Linq.Expressions;

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// Range filters on the types an equality filter converts with the source serializer; the conformance tests compare ranges on
// numbers only.
public class ElasticsearchRangeFilterTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly DateTime DateTimeValue = new(2024, 6, 1, 12, 30, 15, DateTimeKind.Utc);
    private static readonly DateTimeOffset DateTimeOffsetValue = new(2024, 6, 1, 12, 30, 15, TimeSpan.FromHours(2));
#if NET
    private static readonly DateOnly DateOnlyValue = new(2024, 6, 1);
    private static readonly TimeOnly TimeOnlyValue = new(12, 30, 15);
#endif

    // The bounds, an hour or a day before the values.
    private static readonly DateTime DateTimeBound = DateTimeValue.AddHours(-1);
    private static readonly DateTimeOffset DateTimeOffsetBound = DateTimeOffsetValue.AddHours(-1);
#if NET
    private static readonly DateOnly DateOnlyBound = DateOnlyValue.AddDays(-1);
    private static readonly TimeOnly TimeOnlyBound = TimeOnlyValue.AddHours(-1);
#endif

    [Fact]
    public Task DateTime_range() => TestAsync(r => r.DateTime > DateTimeBound, r => r.DateTime < DateTimeBound);

    [Fact]
    public Task DateTimeOffset_range() => TestAsync(r => r.DateTimeOffset > DateTimeOffsetBound, r => r.DateTimeOffset < DateTimeOffsetBound);

#if NET
    [Fact]
    public Task DateOnly_range() => TestAsync(r => r.DateOnly > DateOnlyBound, r => r.DateOnly < DateOnlyBound);

    [Fact]
    public Task TimeOnly_range() => TestAsync(r => r.TimeOnly > TimeOnlyBound, r => r.TimeOnly < TimeOnlyBound);

#endif
    [Fact]
    public Task Decimal_range() => TestAsync(r => r.Price > 8.25m, r => r.Price < 8.25m);

    // The record matches the first filter and not the second.
    private async Task TestAsync(Expression<Func<Record, bool>> matching, Expression<Func<Record, bool>> notMatching)
    {
        var store = ElasticsearchTestStore.Instance.GetVectorStore(new());
        var collection = store.GetCollection<string, Record>(fixture.TestStore.AdjustCollectionName($"range_{TestContext.Current.TestMethod!.MethodName}"));
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await collection.UpsertAsync(
            new Record
            {
                Key = "r",
                DateTime = DateTimeValue,
                DateTimeOffset = DateTimeOffsetValue,
#if NET
                DateOnly = DateOnlyValue,
                TimeOnly = TimeOnlyValue,
#endif
                Price = 8.5m,
                Vector = new float[] { 1, 0, 0, 0 }
            },
            Cancellation);
        await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);

        Assert.Equal(1, await collection.GetAsync(matching, top: 10, cancellationToken: Cancellation).CountAsync(Cancellation));
        Assert.Equal(0, await collection.GetAsync(notMatching, top: 10, cancellationToken: Cancellation).CountAsync(Cancellation));
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public DateTime DateTime { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public DateTimeOffset DateTimeOffset { get; set; }

#if NET
        [VectorStoreData(IsIndexed = true)]
        public DateOnly DateOnly { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public TimeOnly TimeOnly { get; set; }

#endif
        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
