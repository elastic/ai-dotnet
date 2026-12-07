<img align="right" width="auto" height="auto" src="https://www.elastic.co/static-res/images/elastic-logo-200.png"/>

# Elastic AI integrations for .NET

Repository for Elastic's AI integrations for .NET:

- [`Elastic.Elasticsearch.VectorData`](./src/Elastic.Elasticsearch.VectorData): the official Elasticsearch provider
  for [Microsoft.Extensions.VectorData](https://learn.microsoft.com/dotnet/ai/vector-stores/overview).
- [`Elastic.Extensions.AI`](./src/Elastic.Extensions.AI): Elasticsearch embedding generator implementing
  [Microsoft.Extensions.AI](https://learn.microsoft.com/en-us/dotnet/ai/ai-extensions).

## Elastic.Elasticsearch.VectorData

### Introduction

[Microsoft.Extensions.VectorData](https://learn.microsoft.com/dotnet/ai/vector-stores/overview) is the .NET abstraction
for vector stores. It covers creating, listing and deleting collections of records, and uploading, retrieving,
searching and deleting records. An application writes against the abstraction and picks a provider for its database,
so it can start with a free or locally hosted vector store and switch to a service when it needs to scale up.

This repository contains the official Elasticsearch provider. The provider needs
`Microsoft.Extensions.VectorData.Abstractions` and the Elasticsearch client. It does not need Semantic Kernel.

### Migration from `Elastic.SemanticKernel.Connectors.Elasticsearch`

`Elastic.Elasticsearch.VectorData` replaces the package `Elastic.SemanticKernel.Connectors.Elasticsearch`. To migrate
an application:

1. Replace the package reference `Elastic.SemanticKernel.Connectors.Elasticsearch` with
   `Elastic.Elasticsearch.VectorData`.
2. Replace the namespace `Elastic.SemanticKernel.Connectors.Elasticsearch` with `Elastic.Elasticsearch.VectorData`.

The package requires `Microsoft.Extensions.VectorData.Abstractions` 10.11.1 or later. That version has no
`VectorSearchFilter`, so a search takes its filter as a LINQ expression in `VectorSearchOptions<TRecord>.Filter`.

Version 10 of `Microsoft.Extensions.VectorData.Abstractions` also changes these points:

- An application that also uses Semantic Kernel needs Semantic Kernel 1.72.0 or later. Each earlier version that
  depends on `Microsoft.Extensions.VectorData.Abstractions` builds against version 9.
- The key type of a collection must be `object` or the type of the key property of the record. A collection with
  another key type, such as `string` for a `Guid` key property, throws `InvalidOperationException` when the
  application creates it.

The provider follows `Microsoft.Extensions.VectorData`, and so differs from
`Elastic.SemanticKernel.Connectors.Elasticsearch` in these points:

- The score of `SearchAsync` is the value of the distance function of the vector property instead of the Elasticsearch
  `_score`. For `CosineSimilarity` an orthogonal vector scores 0 instead of 0.5, and an opposite vector -1 instead of 0;
  for `EuclideanDistance` an exact match scores 0 instead of 1. To score, `SearchAsync` reads the similarity of the
  field from the mapping of the index. A similarity the distance function cannot score throws
  `InvalidOperationException`. So do the indices of an alias or a pattern with different similarities, and the element
  types `bit` and `byte` with `dot_product`, whose scores Elasticsearch computes another way. An API key without the
  privilege `view_index_metadata` cannot read the mapping, so every `SearchAsync` then throws
  `InvalidOperationException`, which names the privilege and `SemanticKernelConnectorCompatibility`. So does
  `SearchAsync` on an index of a remote cluster, `cluster:index`, whose mapping no client can read.
- A dynamic collection returns the key of a record with the type of the key property, such as a `Guid` or a `long`,
  instead of a `string`. A document id that is not a value of that type as the connector writes it, such as `+5` or an
  uppercase `Guid`, throws `VectorStoreException`.
- An index kind or a distance function that Elasticsearch does not support throws `NotSupportedException` instead of
  `InvalidOperationException`. For a distance function, `SearchAsync` throws it too, also on an existing index, where
  0.3.1 searched and returned the `_score`.
- A new index for `DotProductSimilarity` uses the similarity `max_inner_product` instead of `dot_product`, so it takes
  vectors that are not unit-length. An existing index keeps its similarity, and its scores follow it.
- A vector property that sets an index kind and no distance function gets that index kind in a new index, instead of
  `int8_hnsw`.
- A `decimal` data property is a `double` in a new index instead of a `keyword`, so a filter compares numbers: `8.5` and
  `8.50` are equal, and `10` is greater than `9.5`. Two values that differ only after 15 to 17 significant digits are
  equal in a filter. An existing index keeps its mapping: a filter that compares a `decimal` reads the mapping, and
  throws `NotSupportedException` where the field is not a `double`, as in an index created by 0.3.1, where the API key
  cannot read the mapping, which needs the privilege `view_index_metadata`, or where the index is on a remote cluster.

A collection reads only the fields of the mapping that a search or a filter needs, and keeps them where every index of
its name has them. `EnsureCollectionExistsAsync` and `EnsureCollectionDeletedAsync` read them again, and so does a new
collection object: an index that another process recreates with another mapping needs one of the three.

To keep these six points as `Elastic.SemanticKernel.Connectors.Elasticsearch` 0.3.1 had them, set
`SemanticKernelConnectorCompatibility` to `true` in `ElasticsearchVectorStoreOptions` or
`ElasticsearchCollectionOptions`. With it, `SearchAsync` returns the `_score`, `ScoreThreshold` compares the `_score`,
and no operation reads the mapping. What 0.3.1 refused or got wrong keeps working with it: the filters `r => true` and
`r => false`, on dates, times and `Guid`, and `Any` with `Contains`; a distance function without an index kind; the
distance functions `CosineDistance`, `NegativeDotProductSimilarity` and `EuclideanSquaredDistance`; and a search that
asks for more than 10 records, whose `top` and `Skip` are checked before the request. With it, a filter compares a
`decimal` as 0.3.1 did: an equality or `Contains` throws `NotSupportedException`, and an ordering compares the text of
the `keyword` field of 0.3.1, so `10` is less than `9.5`. A filter on a property with a `[JsonConverter]` sends the
value, as 0.3.1 did, and finds nothing where the converter stored another text.

## Overview

The Elasticsearch provider can be used to access and manage data in Elasticsearch. The provider has the following
characteristics.

| Feature Area                          | Support                                                                                                                                                                                                          |
| ------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Collection maps to                    | Elasticsearch index                                                                                                                                                                                              |
| Supported key property types          | <ul><li>`string`</li><li>`long`</li><li>`Guid`</li></ul>                                                                                                                                                         |
| Supported auto-generated key types    | `Guid`                                                                                                                                                                                                           |
| Supported data property types         | All types that are supported by `System.Text.Json` (either built-in or by using a custom converter)                                                                                                              |
| Supported vector property types       | <ul><li>`Embedding<float>`</li><li>`float[]`</li><li>`ICollection<float>`</li><li>`IEnumerable<float>`</li><li>`IList<float>`</li><li>`IReadOnlyCollection<float>`</li><li>`IReadOnlyList<float>`</li><li>`ReadOnlyMemory<float>`</li></ul> |
| Supported index types                 | <ul><li>HNSW (32, 8, or 4 bit or BBQ)</li><li>FLAT (32, 8, or 4 bit or BBQ)</li></ul>                                                                                                                            |
| Supported distance functions          | <ul><li>CosineSimilarity</li><li>CosineDistance</li><li>DotProductSimilarity</li><li>NegativeDotProductSimilarity</li><li>EuclideanDistance</li><li>EuclideanSquaredDistance</li><li>MaxInnerProduct</li></ul> |
| Supported filters                     | LINQ expressions with: <ul><li>Comparison</li><li>`Contains` on a collection</li><li>`Any` with `Contains` on a collection</li><li>Equality and inequality</li><li>Logical AND, NOT and OR</li></ul> |
| Supports multiple vectors in a record | Yes                                                                                                                                                                                                              |
| IsIndexed supported?                  | Yes                                                                                                                                                                                                              |
| IsFullTextIndexed supported?          | Yes                                                                                                                                                                                                              |
| StorageName supported?                | Only in the definition of a dynamic collection. A typed record uses `JsonSerializerOptions` and `JsonPropertyNameAttribute` instead. [See here for more info.](#data-mapping)                                    |
| HybridSearch supported?               | Yes                                                                                                                                                                                                              |
| ScoreThreshold supported?             | In `SearchAsync`. `HybridSearchAsync` scores with reciprocal rank fusion and throws `NotSupportedException`.                                                                                                       |

The score of `SearchAsync` comes from the Elasticsearch `_score`, a float, which loses the distances close to the query:
against Elasticsearch 8.19, an `EuclideanDistance` below about 0.0002, a `EuclideanSquaredDistance` or a
`CosineDistance` below about 0.0000001 comes back as 0, and a similarity that close to 1 as 1. With `ScoreThreshold`,
the search gets the vector of every hit, compares the threshold with the value of the distance function computed from
it, and returns that value as the score. In an index that quantizes the vectors (`int8` and `int4` index kinds),
Elasticsearch scores the best candidates again from their vectors.

In a filter, dates compare as instants and to the millisecond, as a date field keeps them: a `DateTime` with the kind
`Unspecified` counts as UTC, one with the kind `Local` converts with its offset, and the ticks below a millisecond do not
count. `string.Contains` on a full-text property is not supported in a filter; `HybridSearchAsync` searches the text.
`Contains` and `Any` on a list of `DateTime`, `DateTimeOffset` or `decimal` throw `NotSupportedException`: a list is
indexed as `keyword`, which compares the text of an element, and equal dates or decimals can have different texts.
A `null` among the values of `Any` with `Contains` throws `NotSupportedException`, since Elasticsearch does not index the
`null` elements of a list. A filter that compares a property with a `[JsonConverter]` to a value throws
`NotSupportedException`: the converter can store a text that the value of the filter is not, such as a `Guid` without
hyphens. A comparison with `null` works, since it compares the presence of the field, unless the converter handles
`null`. In an equality, `Contains` or `Any`, a converter of the source serializer writes the value of the filter too
only for a `decimal`, a `Guid`, a `DateOnly` or a `TimeOnly`, and in `Any` also for a `float`, a `double` or a `ulong`.
For a `DateTime` or a `DateTimeOffset`, every comparison takes the date as the converter writes it, as 0.3.1 did in a
range, and to the precision of its text, such as the second for a format without milliseconds; without a converter, as
an instant to the millisecond. For other types, such as `string`, the other numbers and `bool`, the filter sends the
value, and does not find a record whose converter stored another text. A search throws `ArgumentOutOfRangeException` for
`top` below 1, a negative `Skip`, or `top` and `Skip` together above the 10,000 nearest neighbors Elasticsearch finds.

## Getting Started

### Setting up Elasticsearch

The simplest way to get set up with Elasticsearch is to create a managed deployment on Elastic Cloud. [Signup for a free trial](https://cloud.elastic.co/registration?onboarding_token=vectorsearch&utm_source=semantickernel&utm_content=documentation).

If you prefer to install and manage Elasticsearch yourself and run with authentication you can download the latest version from the Elastic 
[downloads page](https://www.elastic.co/downloads/elasticsearch).

To [run Elasticsearch locally](https://www.elastic.co/guide/en/elasticsearch/reference/current/run-elasticsearch-locally.html) for local development or testing run the `start-local` script with one command: 

```bash
curl -fsSL https://elastic.co/start-local | sh
```

### Using the Elasticsearch provider

Add the NuGet package of the Elasticsearch provider to your project.

```dotnetcli
dotnet add package Elastic.Elasticsearch.VectorData --prerelease
```

You can add the vector store to the `IServiceCollection` dependency injection container with the extension methods of
this package.

```csharp
using Elastic.Clients.Elasticsearch;

// Using IServiceCollection with ASP.NET Core.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddElasticsearchVectorStore(new ElasticsearchClientSettings(new Uri("http://localhost:9200")));
```

Extension methods that take no parameters are also provided. These require an instance of the `Elastic.Clients.Elasticsearch.ElasticsearchClient` class to be separately registered with the dependency injection container.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Elastic.Clients.Elasticsearch;

// Using IServiceCollection with ASP.NET Core.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ElasticsearchClient>(sp =>
    new ElasticsearchClient(new ElasticsearchClientSettings(new Uri("http://localhost:9200"))));
builder.Services.AddElasticsearchVectorStore();
```

You can construct an Elasticsearch Vector Store instance directly.

```csharp
using Elastic.Elasticsearch.VectorData;
using Elastic.Clients.Elasticsearch;

var vectorStore = new ElasticsearchVectorStore(
    new ElasticsearchClient(new ElasticsearchClientSettings(new Uri("http://localhost:9200"))),
    ownsClient: true);
```

It is possible to construct a direct reference to a named collection.

```csharp
using Elastic.Elasticsearch.VectorData;
using Elastic.Clients.Elasticsearch;

var collection = new ElasticsearchCollection<string, Hotel>(
    new ElasticsearchClient(new ElasticsearchClientSettings(new Uri("http://localhost:9200"))),
    "hotels",
    ownsClient: true);
```

## Data mapping

The Elasticsearch provider uses `System.Text.Json.JsonSerializer` to do mapping.
Since Elasticsearch stores documents with a separate key/id and value, the mapper will serialize all properties except for the key to a JSON object
and use that as the value.

Usage of the `JsonPropertyNameAttribute` is supported if a different storage name to the
data model property name is required. It is also possible to use a custom `JsonSerializerOptions` instance with a customized property naming policy. To enable this, 
a custom source serializer must be configured.

```csharp
using System.Text.Json;
using Elastic.Elasticsearch.VectorData;
using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Serialization;
using Elastic.Transport;

var nodePool = new SingleNodePool(new Uri("http://localhost:9200"));
var settings = new ElasticsearchClientSettings(
    nodePool,
    sourceSerializer: (defaultSerializer, settings) =>
        new DefaultSourceSerializer(settings, options => 
            options.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper));
var client = new ElasticsearchClient(settings);

var collection = new ElasticsearchCollection<string, Hotel>(
    client,
    "hotelsjson",
    ownsClient: true);
```

As an alternative, the `DefaultFieldNameInferrer` lambda function can be configured to achieve the same result or to even further customize property naming based on dynamic conditions.

```csharp
using System.Text.Json;
using Elastic.Elasticsearch.VectorData;
using Elastic.Clients.Elasticsearch;

var settings = new ElasticsearchClientSettings(new Uri("http://localhost:9200"));
settings.DefaultFieldNameInferrer(name => JsonNamingPolicy.SnakeCaseUpper.ConvertName(name));
var client = new ElasticsearchClient(settings);

var collection = new ElasticsearchCollection<string, Hotel>(
    client,
    "hotelsjson",
    ownsClient: true);
```

Since a naming policy of snake case upper was chosen, here is an example of how this data type will be set in Elasticsearch.
Also note the use of `JsonPropertyNameAttribute` on the `Description` property to further customize the storage naming.

```csharp
using System.Text.Json.Serialization;
using Microsoft.Extensions.VectorData;

public class Hotel
{
    [VectorStoreKey]
    public string HotelId { get; set; }

    [VectorStoreData(IsIndexed = true)]
    public string HotelName { get; set; }

    [JsonPropertyName("HOTEL_DESCRIPTION")]
    [VectorStoreData(IsFullTextIndexed = true)]
    public string Description { get; set; }

    [VectorStoreVector(4, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Hnsw)]
    public ReadOnlyMemory<float>? DescriptionEmbedding { get; set; }
}
```

```json
{
  "_index" : "hotelsjson",
  "_id" : "h1",
  "_source" : {
    "HOTEL_NAME" : "Hotel Happy",
    "HOTEL_DESCRIPTION" : "A place where everyone can be happy.",
    "DESCRIPTION_EMBEDDING" : [
      0.9,
      0.1,
      0.1,
      0.1
    ]
  }
}
```

## License

This repository is licensed under the Apache 2.0 license.
