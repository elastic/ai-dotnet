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

    // A typed collection reads a key only from the id the connector writes for it, as a dynamic collection does: "+5" or an upper
    // case Guid would read as a key that writes back to another id, so Get and Delete of that key would miss the document. Such an
    // id, and one that is no key, throws VectorStoreException.
    [Theory]
    [InlineData("abc", null)]
    [InlineData("6F9619FF-8B86-D011-B42D-00C04FC964FF", null)]
    [InlineData("6f9619ff8b86d011b42d00c04fc964ff", null)]
    [InlineData("6f9619ff-8b86-d011-b42d-00c04fc964ff", "6f9619ff-8b86-d011-b42d-00c04fc964ff")]
    public async Task A_typed_collection_reads_a_Guid_key_only_from_the_id_the_connector_writes(string id, string? key)
    {
        var guids = fixture.TestStore.DefaultVectorStore.GetCollection<Guid, GuidRecord>(fixture.TestStore.AdjustCollectionName("typed_guid_key"));
        await guids.EnsureCollectionDeletedAsync(Cancellation);
        await guids.EnsureCollectionExistsAsync(Cancellation);
        await WriteDocumentAsync(guids.Name, id);

        if (key is null)
        {
            await Assert.ThrowsAsync<VectorStoreException>(() => guids.GetAsync(r => true, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        }
        else
        {
            Assert.Equal(new Guid(key), (await guids.GetAsync(r => true, top: 10, cancellationToken: Cancellation).SingleAsync(Cancellation)).Key);
        }
    }

    [Theory]
    [InlineData("+5", null)]
    [InlineData(" 5", null)]
    [InlineData("05", null)]
    [InlineData("5", 5L)]
    [InlineData("-5", -5L)]
    public async Task A_typed_collection_reads_a_long_key_only_from_the_id_the_connector_writes(string id, long? key)
    {
        var longs = fixture.TestStore.DefaultVectorStore.GetCollection<long, LongRecord>(fixture.TestStore.AdjustCollectionName("typed_long_key"));
        await longs.EnsureCollectionDeletedAsync(Cancellation);
        await longs.EnsureCollectionExistsAsync(Cancellation);
        await WriteDocumentAsync(longs.Name, id);

        if (key is null)
        {
            await Assert.ThrowsAsync<VectorStoreException>(() => longs.GetAsync(r => true, top: 10, cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask());
        }
        else
        {
            Assert.Equal(key, (await longs.GetAsync(r => true, top: 10, cancellationToken: Cancellation).SingleAsync(Cancellation)).Key);
        }
    }

    [Fact]
    public async Task A_dynamic_collection_throws_VectorStoreException_for_an_id_that_is_not_a_key()
    {
        using var collection = await CreateCollectionAsync(nameof(A_dynamic_collection_throws_VectorStoreException_for_an_id_that_is_not_a_key));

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
            nameof(The_VectorStoreException_for_an_id_that_is_not_a_key_has_the_metadata_of_the_operation));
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

    private async Task<VectorStoreCollection<object, Dictionary<string, object?>>> CreateCollectionAsync(string name)
    {
        VectorStoreCollectionDefinition definition = new()
        {
            Properties =
            [
                new VectorStoreKeyProperty("Key", typeof(Guid)),
                new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), 4)
            ]
        };

        var store = fixture.TestStore.DefaultVectorStore;
        var collection = store.GetDynamicCollection(fixture.TestStore.AdjustCollectionName(name), definition);
        await collection.EnsureCollectionDeletedAsync(Cancellation);
        await collection.EnsureCollectionExistsAsync(Cancellation);

        // Written without the connector, with an _id that is not a Guid.
        await WriteDocumentAsync(collection.Name, "abc");

        return collection;
    }


    // A document written without the connector, with the id.
    private static Task<string> WriteDocumentAsync(string index, string id)
        => ElasticsearchRequests.WriteDocumentAsync(ElasticsearchTestStore.Instance.Client, index, id);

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
