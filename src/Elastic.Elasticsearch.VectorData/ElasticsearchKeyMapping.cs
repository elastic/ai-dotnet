using System;
using System.Globalization;

using Microsoft.Extensions.VectorData;

namespace Elastic.Elasticsearch.VectorData;

/// <summary>
/// Contains helper methods for mapping keys to and from the format required by Elasticsearch.
/// </summary>
internal static class ElasticsearchKeyMapping
{
    public static TKey ElasticsearchIdToKey<TKey>(string id)
    {
        if (typeof(TKey) == typeof(object))
        {
            return (TKey)(object)id;
        }

        if (typeof(TKey) == typeof(string))
        {
            return (TKey)(object)id;
        }

        // As Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did: an id that is not a value of the key type throws
        // FormatException.
        if (typeof(TKey) == typeof(long))
        {
            return (TKey)(object)long.Parse(id, CultureInfo.InvariantCulture);
        }

        if (typeof(TKey) == typeof(Guid))
        {
            return (TKey)(object)Guid.Parse(id);
        }

        throw new NotSupportedException($"The provided key type '{typeof(TKey).Name}' is not supported by Elasticsearch.");
    }

    public static object ElasticsearchIdToKey(string id, Type keyType)
    {
        if (keyType == typeof(object) || keyType == typeof(string))
        {
            return id;
        }

        // Only the text the connector writes for a key: the key of "+5", " 5" or "05" would stand for the id "5", which is
        // another document.
        if (keyType == typeof(long))
        {
            return long.TryParse(id, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                && string.Equals(number.ToString(CultureInfo.InvariantCulture), id, StringComparison.Ordinal)
                    ? number
                    : throw NotAKey(id, keyType);
        }

        if (keyType == typeof(Guid))
        {
            return Guid.TryParse(id, out var guid) && string.Equals(guid.ToString(), id, StringComparison.Ordinal)
                ? guid
                : throw NotAKey(id, keyType);
        }

        throw new NotSupportedException($"The provided key type '{keyType.Name}' is not supported by Elasticsearch.");
    }

    // A document written by other code can have an _id that is not a value of the key type. A dynamic collection throws
    // VectorStoreException for it, and with SemanticKernelConnectorCompatibility returns it as a string, as
    // Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did.
    private static VectorStoreException NotAKey(string id, Type keyType)
        => new($"The document id '{id}' is not a value of the key type '{keyType.Name}'.");

    public static string KeyToElasticsearchId<TKey>(TKey key)
        where TKey : notnull
    {
        return key switch
        {
            string value => value,
            long value => value.ToString(CultureInfo.InvariantCulture),
            Guid value => value.ToString(),
            _ => throw new NotSupportedException($"The provided key type '{key.GetType().Name}' is not supported by Elasticsearch.")
        };
    }
}
