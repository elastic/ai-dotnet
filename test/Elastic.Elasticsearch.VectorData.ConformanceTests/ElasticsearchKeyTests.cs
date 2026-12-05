// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;

using Microsoft.Extensions.VectorData;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

// A document whose _id is not a value of the type of the key property, as an index written by other code can hold.
public class ElasticsearchKeyTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // A typed collection reads the id as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did, with SemanticKernelConnectorCompatibility
    // and without it: an id that is not a Guid throws FormatException, and "+5" is the long 5.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_typed_collection_reads_the_id_as_0_3_1(bool compatibility)
    {
        var store = ElasticsearchTestStore.Instance.GetVectorStore(new() { SemanticKernelConnectorCompatibility = compatibility });

        var guids = store.GetCollection<Guid, GuidRecord>(fixture.TestStore.AdjustCollectionName($"typed_guid_key_{compatibility}"));
        await guids.EnsureCollectionDeletedAsync(Cancellation);
        await guids.EnsureCollectionExistsAsync(Cancellation);
        await WriteDocumentAsync(guids.Name, "abc");

        await Assert.ThrowsAsync<FormatException>(() => guids.GetAsync(r => true, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        var longs = store.GetCollection<long, LongRecord>(fixture.TestStore.AdjustCollectionName($"typed_long_key_{compatibility}"));
        await longs.EnsureCollectionDeletedAsync(Cancellation);
        await longs.EnsureCollectionExistsAsync(Cancellation);
        await WriteDocumentAsync(longs.Name, "+5");

        var record = await longs.GetAsync(r => true, top: 10, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal(5, record.Key);
    }

    [Fact]
    public async Task A_dynamic_collection_throws_VectorStoreException_for_an_id_that_is_not_a_key()
    {
        using var collection = await CreateCollectionAsync(nameof(A_dynamic_collection_throws_VectorStoreException_for_an_id_that_is_not_a_key), compatibility: false);

        var exception = await Assert.ThrowsAsync<VectorStoreException>(
            () => collection.GetAsync(r => true, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains("'abc'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Guid", exception.Message, StringComparison.Ordinal);
    }

    // An id that the connector never writes, though long.TryParse or Guid.TryParse takes it: a sign, a space, a leading zero, or a
    // Guid that is not lowercase with hyphens. Its key would stand for another id, the one the connector writes, so the record
    // could not be read or deleted by it: the dynamic collection throws.
    [Theory]
    [InlineData("long", "+5")]
    [InlineData("long", " 5")]
    [InlineData("long", "05")]
    [InlineData("long", "-0")]
    [InlineData("Guid", "6f9619ff8b86d011b42d00c04fc964ff")]
    [InlineData("Guid", "{6f9619ff-8b86-d011-b42d-00c04fc964ff}")]
    [InlineData("Guid", "(6f9619ff-8b86-d011-b42d-00c04fc964ff)")]
    [InlineData("Guid", "6F9619FF-8B86-D011-B42D-00C04FC964FF")]
    public async Task A_dynamic_collection_throws_VectorStoreException_for_an_id_the_connector_does_not_write(string keyType, string id)
    {
        VectorStoreCollectionDefinition definition = new()
        {
            Properties =
            [
                new VectorStoreKeyProperty("Key", keyType == "long" ? typeof(long) : typeof(Guid)),
                new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), 4)
            ]
        };
        using var collection = fixture.TestStore.DefaultVectorStore.GetDynamicCollection(fixture.TestStore.AdjustCollectionName($"written_id_{keyType}"), definition);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);
        await WriteDocumentAsync(collection.Name, id);

        var exception = await Assert.ThrowsAsync<VectorStoreException>(
            () => collection.GetAsync(r => true, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        Assert.Contains($"'{id}'", exception.Message, StringComparison.Ordinal);
    }

    // The exception names the store, the collection and the operation, as the other exceptions of the collection do.
    [Fact]
    public async Task The_VectorStoreException_for_an_id_that_is_not_a_key_has_the_metadata_of_the_operation()
    {
        using var collection = await CreateCollectionAsync(
            nameof(The_VectorStoreException_for_an_id_that_is_not_a_key_has_the_metadata_of_the_operation), compatibility: false);
        var metadata = (VectorStoreCollectionMetadata)collection.GetService(typeof(VectorStoreCollectionMetadata))!;

        var get = await Assert.ThrowsAsync<VectorStoreException>(
            () => collection.GetAsync(r => true, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        var search = await Assert.ThrowsAsync<VectorStoreException>(
            () => collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0, 0]), top: 1, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());

        foreach (var exception in new[] { get, search })
        {
            Assert.Equal(metadata.VectorStoreSystemName, exception.VectorStoreSystemName);
            Assert.Equal(metadata.VectorStoreName, exception.VectorStoreName);
            Assert.Equal(collection.Name, exception.CollectionName);
            Assert.Equal("search", exception.OperationName);
        }
    }

    // With SemanticKernelConnectorCompatibility a dynamic collection returns the string id, as 0.3.1 did.
    [Fact]
    public async Task Compatibility_returns_the_id_of_a_dynamic_collection_as_a_string()
    {
        using var collection = await CreateCollectionAsync(nameof(Compatibility_returns_the_id_of_a_dynamic_collection_as_a_string), compatibility: true);

        var record = await collection.GetAsync(r => true, top: 10, cancellationToken: Cancellation).SingleAsync(Cancellation);

        Assert.Equal("abc", record["Key"]);
    }

    private async Task<VectorStoreCollection<object, Dictionary<string, object?>>> CreateCollectionAsync(string name, bool compatibility)
    {
        VectorStoreCollectionDefinition definition = new()
        {
            Properties =
            [
                new VectorStoreKeyProperty("Key", typeof(Guid)),
                new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), 4)
            ]
        };

        var store = ElasticsearchTestStore.Instance.GetVectorStore(new() { SemanticKernelConnectorCompatibility = compatibility });
        var collection = store.GetDynamicCollection(fixture.TestStore.AdjustCollectionName(name), definition);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);

        // Written without the connector, with an _id that is not a Guid.
        await WriteDocumentAsync(collection.Name, "abc");

        return collection;
    }

    private const string Document = /*lang=json,strict*/ """{"vector":[1,0,0,0]}""";

    // A document written without the connector, with the id.
    private static Task<string> WriteDocumentAsync(string index, string id)
        => ElasticsearchRequests.SendAsync(
            ElasticsearchTestStore.Instance.Client, Transport.HttpMethod.PUT, $"/{index}/_doc/{Uri.EscapeDataString(id)}?refresh=true", Document);

    public sealed class GuidRecord
    {
        [VectorStoreKey]
        public Guid Key { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    public sealed class LongRecord
    {
        [VectorStoreKey]
        public long Key { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }
}
