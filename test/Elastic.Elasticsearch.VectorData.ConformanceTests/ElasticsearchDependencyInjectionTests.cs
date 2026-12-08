// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Elastic.Clients.Elasticsearch;
using Elastic.Transport;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
