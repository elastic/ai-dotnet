// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Linq.Expressions;

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// A date on the whole second: a filter must not take the whole second, nor round the bound of a range to the end of the second.
public class ElasticsearchDateFilterTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset WholeSecond = new(2024, 6, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTime WholeSecondUtc = new(2024, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    private static readonly Record[] Records =
    [
        new() { Key = "000", Dto = WholeSecond, Dt = WholeSecondUtc, Vector = new float[] { 1, 0, 0, 0 } },
        new() { Key = "123", Dto = WholeSecond.AddMilliseconds(123), Dt = WholeSecondUtc.AddMilliseconds(123), Vector = new float[] { 0, 1, 0, 0 } },
        new() { Key = "999", Dto = WholeSecond.AddMilliseconds(999), Dt = WholeSecondUtc.AddMilliseconds(999), Vector = new float[] { 0, 0, 1, 0 } },
        new() { Key = "next", Dto = WholeSecond.AddSeconds(1), Dt = WholeSecondUtc.AddSeconds(1), Vector = new float[] { 0, 0, 0, 1 } },
    ];

    public static TheoryData<string> Filters => [.. FilterExpressions.Keys];

    private static readonly Dictionary<string, Expression<Func<Record, bool>>> FilterExpressions = new()
    {
        ["Dto == whole second"] = r => r.Dto == WholeSecond,
        ["Dto != whole second"] = r => r.Dto != WholeSecond,
        ["Dto > whole second"] = r => r.Dto > WholeSecond,
        ["Dto <= whole second"] = r => r.Dto <= WholeSecond,
        ["Dt == whole second"] = r => r.Dt == WholeSecondUtc,
        ["Dt > whole second"] = r => r.Dt > WholeSecondUtc,
    };

    // The keys of the records the filter returns, against the keys of the records C# returns for it.
    [Theory]
    [MemberData(nameof(Filters))]
    public async Task Date_on_the_whole_second(string filter)
    {
        var collection = await CreateCollectionAsync();
        var expected = Records.Where(FilterExpressions[filter].Compile()).Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal).ToList();

        var actual = (await collection.GetAsync(FilterExpressions[filter], top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation))
            .Select(r => r.Key).OrderBy(key => key, StringComparer.Ordinal).ToList();

        Assert.Equal(expected, actual);
    }

    // Dates compare as instants and to the millisecond: a DateTime with the kind Unspecified counts as UTC, one with the kind Local
    // converts with its offset, and the ticks below a millisecond do not count. Each finds the record of the whole second.
    [Fact]
    public async Task Dates_compare_as_instants_to_the_millisecond()
    {
        var collection = await CreateCollectionAsync();
        var unspecified = DateTime.SpecifyKind(WholeSecondUtc, DateTimeKind.Unspecified);
        var local = WholeSecondUtc.ToLocalTime();
        var tick = WholeSecondUtc.AddTicks(1);
        var offsetTick = WholeSecond.AddTicks(1);

        foreach (var filter in new Expression<Func<Record, bool>>[] { r => r.Dt == unspecified, r => r.Dt == local, r => r.Dt == tick, r => r.Dto == offsetTick })
        {
            var keys = (await collection.GetAsync(filter, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation)).Select(r => r.Key);

            Assert.Equal(["000"], keys);
        }
    }

    private async Task<VectorStoreCollection<string, Record>> CreateCollectionAsync()
    {
        var collection = fixture.TestStore.DefaultVectorStore.GetCollection<string, Record>("datefilters");
        if (!await collection.CollectionExistsAsync(Cancellation))
        {
            await collection.EnsureCollectionExistsAsync(Cancellation);
            await collection.UpsertAsync(Records, Cancellation);
            await ElasticsearchTestStore.Instance.RefreshAsync(collection.Name);
        }

        return collection;
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public DateTimeOffset Dto { get; set; }

        [VectorStoreData(IsIndexed = true)]
        public DateTime Dt { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
