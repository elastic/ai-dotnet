// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Clients.Elasticsearch;
using Elastic.Elasticsearch.VectorData.ConformanceTests.Support;
using Elastic.Transport;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.VectorData;

using VectorData.ConformanceTests;

using Xunit;

namespace Elastic.Elasticsearch.VectorData.ConformanceTests;

public class ElasticsearchDependencyInjectionTests
    : DependencyInjectionTests<ElasticsearchVectorStore, ElasticsearchCollection<string, DependencyInjectionTests<string>.Record>, string, DependencyInjectionTests<string>.Record>
{
    // The connector takes no configuration: the delegates give it the client.
    protected override void PopulateConfiguration(ConfigurationManager configuration, object? serviceKey = null)
    {
    }

    private static readonly IElasticsearchClientSettings ClientSettings =
        new ElasticsearchClientSettings(new SingleNodePool(new Uri("https://localhost:9200"))).Authentication(new ApiKey("fakeKey"));

    private static ElasticsearchClient CreateClient() => new(new Uri("http://localhost:9200"));

    public override IEnumerable<Func<IServiceCollection, object?, string, ServiceLifetime, IServiceCollection>> CollectionDelegates
    {
        get
        {
            yield return (services, serviceKey, name, lifetime) => serviceKey is null
                ? services.AddSingleton(_ => CreateClient()).AddElasticsearchCollection<string, Record>(name, lifetime: lifetime)
                : services.AddSingleton(_ => CreateClient()).AddKeyedElasticsearchCollection<string, Record>(serviceKey, name, lifetime: lifetime);

            yield return (services, serviceKey, name, lifetime) => serviceKey is null
                ? services.AddElasticsearchCollection<string, Record>(name, _ => CreateClient(), lifetime: lifetime)
                : services.AddKeyedElasticsearchCollection<string, Record>(serviceKey, name, _ => CreateClient(), lifetime: lifetime);

            yield return (services, serviceKey, name, lifetime) => serviceKey is null
                ? services.AddElasticsearchCollection<string, Record>(name, ClientSettings, lifetime: lifetime)
                : services.AddKeyedElasticsearchCollection<string, Record>(serviceKey, name, ClientSettings, lifetime: lifetime);
        }
    }

    public override IEnumerable<Func<IServiceCollection, object?, ServiceLifetime, IServiceCollection>> StoreDelegates
    {
        get
        {
            yield return (services, serviceKey, lifetime) => serviceKey is null
                ? services.AddSingleton(_ => CreateClient()).AddElasticsearchVectorStore(lifetime: lifetime)
                : services.AddSingleton(_ => CreateClient()).AddKeyedElasticsearchVectorStore(serviceKey, lifetime: lifetime);

            yield return (services, serviceKey, lifetime) => serviceKey is null
                ? services.AddElasticsearchVectorStore(_ => CreateClient(), lifetime: lifetime)
                : services.AddKeyedElasticsearchVectorStore(serviceKey, _ => CreateClient(), lifetime: lifetime);

            yield return (services, serviceKey, lifetime) => serviceKey is null
                ? services.AddElasticsearchVectorStore(ClientSettings, lifetime: lifetime)
                : services.AddKeyedElasticsearchVectorStore(serviceKey, ClientSettings, lifetime: lifetime);
        }
    }

    // The registrations copy the options of the store to add the embedding generator of the services; the copy keeps
    // SemanticKernelConnectorCompatibility, so a filter that compares a decimal for equality throws before any request.
    [Fact]
    public async Task The_copy_of_the_store_options_keeps_SemanticKernelConnectorCompatibility()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator>(new CountingEmbeddingGenerator());
        services.AddElasticsearchVectorStore(_ => CreateClient(), _ => new ElasticsearchVectorStoreOptions { SemanticKernelConnectorCompatibility = true });
        using var provider = services.BuildServiceProvider();
        var collection = provider.GetRequiredService<ElasticsearchVectorStore>().GetCollection<string, PriceRecord>("prices");

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Price == 8.5m, top: 1, cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken).AsTask());
    }

    // The same for the options of a collection.
    [Fact]
    public async Task The_copy_of_the_collection_options_keeps_SemanticKernelConnectorCompatibility()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator>(new CountingEmbeddingGenerator());
        services.AddElasticsearchCollection<string, PriceRecord>("prices", _ => CreateClient(), _ => new ElasticsearchCollectionOptions { SemanticKernelConnectorCompatibility = true });
        using var provider = services.BuildServiceProvider();
        var collection = provider.GetRequiredService<ElasticsearchCollection<string, PriceRecord>>();

        await Assert.ThrowsAsync<NotSupportedException>(
            () => collection.GetAsync(r => r.Price == 8.5m, top: 1, cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken).AsTask());
    }

    public sealed class PriceRecord
    {
        [VectorStoreKey]
        public string Key { get; set; } = "";

        [VectorStoreData(IsIndexed = true)]
        public decimal Price { get; set; }

        [VectorStoreVector(4)]
        public ReadOnlyMemory<float> Vector { get; set; }
    }

    [Fact]
    public void ClientSettingsCantBeNull()
    {
        IServiceCollection services = new ServiceCollection();

        Assert.Throws<ArgumentNullException>(() => services.AddElasticsearchVectorStore(clientSettings: null!));
        Assert.Throws<ArgumentNullException>(() => services.AddKeyedElasticsearchVectorStore(serviceKey: "notNull", clientSettings: null!));
        Assert.Throws<ArgumentNullException>(() => services.AddElasticsearchCollection<string, Record>(name: "notNull", clientSettings: null!));
        Assert.Throws<ArgumentNullException>(() => services.AddKeyedElasticsearchCollection<string, Record>(serviceKey: "notNull", name: "notNull", clientSettings: null!));
    }
}
