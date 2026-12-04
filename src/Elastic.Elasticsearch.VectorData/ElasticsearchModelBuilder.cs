using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

using Elastic.Clients.Elasticsearch;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData.ProviderServices;

namespace Elastic.Elasticsearch.VectorData;

internal sealed class ElasticsearchModelBuilder :
    CollectionModelBuilder
{
    internal const string SupportedVectorTypes =
        "ReadOnlyMemory<float>, " +
        "IEnumerable<float>, " +
        "IReadOnlyCollection<float>, " +
        "ICollection<float>, " +
        "IReadOnlyList<float>, " +
        "IList<float>, " +
        "Embedding<float>, " +
        "or float[]";

    private static CollectionModelBuildingOptions GetModelBuildOptions()
    {
        return new CollectionModelBuildingOptions
        {
            RequiresAtLeastOneVector = false,
            SupportsMultipleVectors = true,
            UsesExternalSerializer = true
        };
    }

    private readonly IElasticsearchClientSettings _clientSettings;

    public ElasticsearchModelBuilder(IElasticsearchClientSettings clientSettings) :
        base(GetModelBuildOptions())
    {
        _clientSettings = clientSettings;
    }

    protected override void ValidateKeyProperty(KeyPropertyModel keyProperty)
    {
        base.ValidateKeyProperty(keyProperty);

        var type = keyProperty.Type;

        if ((type != typeof(string)) && (type != typeof(long)) && (type != typeof(Guid)))
        {
            throw new NotSupportedException(
                $"Property '{keyProperty.ModelName}' has unsupported type '{type.Name}'. Key properties must be one of the supported types: string, long, Guid.");
        }
    }

    protected override bool IsDataPropertyTypeValid(Type type, [NotNullWhen(false)] out string? supportedTypes)
    {
        supportedTypes = null;
        return true;
    }

    protected override bool IsVectorPropertyTypeValid(Type type, [NotNullWhen(false)] out string? supportedTypes)
    {
        return IsVectorPropertyTypeValidCore(type, out supportedTypes);
    }

    internal static bool IsVectorPropertyTypeValidCore(Type type, [NotNullWhen(false)] out string? supportedTypes)
    {
        supportedTypes = SupportedVectorTypes;

        return (type == typeof(ReadOnlyMemory<float>)) ||
               (type == typeof(ReadOnlyMemory<float>?)) ||
               (type == typeof(IEnumerable<float>)) ||
               (type == typeof(IReadOnlyCollection<float>)) ||
               (type == typeof(ICollection<float>)) ||
               (type == typeof(IReadOnlyList<float>)) ||
               (type == typeof(IList<float>)) ||
               (type == typeof(Embedding<float>)) ||
               (type == typeof(float[]));
    }

    protected override void Customize()
    {
        // The storage names must match the field names that the Elasticsearch client writes. A typed record goes
        // through the source serializer of the client, so its names come from `Inferrer.PropertyName`, which
        // prioritizes `JsonPropertyName` attributes and falls back to the `DefaultFieldNameInferrer` function. For
        // the same reason, the base builder ignores a storage name that the user sets on a typed record. A property
        // of a dynamic model has no CLR property. A storage name from its definition wins, unless it is the same
        // string instance as the model name, which the check below cannot tell from an unset one. A property with
        // no storage name goes to `DefaultFieldNameInferrer` directly, which by default redirects to the
        // `JsonSerializerOptions.PropertyNamingPolicy.ConvertName()` method.

        foreach (var property in Properties)
        {
            if (!ReferenceEquals(property.StorageName, property.ModelName))
            {
                // `StorageName` resolves to `ModelName` if not overwritten.
                continue;
            }

            property.StorageName = property.PropertyInfo is { } propertyInfo
                ? _clientSettings.Inferrer.PropertyName(propertyInfo)
                : _clientSettings.DefaultFieldNameInferrer(property.ModelName);
        }
    }
}
