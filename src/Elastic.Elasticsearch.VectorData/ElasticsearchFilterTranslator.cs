using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.QueryDsl;

using Microsoft.Extensions.VectorData.ProviderServices;
using Microsoft.Extensions.VectorData.ProviderServices.Filter;

namespace Elastic.Elasticsearch.VectorData;

internal sealed class ElasticsearchFilterTranslator :
    FilterTranslatorBase
{
    private readonly IElasticsearchClientSettings _elasticsearchClientSettings;
    private readonly bool _semanticKernelConnectorCompatibility;
    private readonly List<PropertyModel> _decimalProperties = [];

    public ElasticsearchFilterTranslator(IElasticsearchClientSettings elasticsearchClientSettings, bool semanticKernelConnectorCompatibility)
    {
        _elasticsearchClientSettings = elasticsearchClientSettings;
        _semanticKernelConnectorCompatibility = semanticKernelConnectorCompatibility;
    }

    /// <summary>
    /// Gets the decimal properties the filter compares with a value. A filter compares a decimal as a number, which takes a double
    /// field, so the collection checks the mapping of the index for them before the request.
    /// </summary>
    public IReadOnlyCollection<PropertyModel> DecimalProperties => _decimalProperties;

    public Query? Translate(LambdaExpression? lambdaExpression, CollectionModel model)
    {
        if (lambdaExpression is null)
        {
            return null;
        }

        var preprocessedExpression = PreprocessFilter(lambdaExpression, model, new FilterPreprocessingOptions());

        return Translate(preprocessedExpression);
    }

    private Query Translate(Expression? node)
    {
        return node switch
        {
            BinaryExpression { NodeType: ExpressionType.Equal } equal => TranslateEqual(equal.Left, equal.Right),
            BinaryExpression { NodeType: ExpressionType.NotEqual } notEqual => TranslateEqual(notEqual.Left, notEqual.Right, negated: true),

            BinaryExpression
            {
                NodeType: ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
            } comparison => TranslateComparison(comparison),

            BinaryExpression { NodeType: ExpressionType.AndAlso } andAlso => TranslateAndAlso(andAlso.Left, andAlso.Right),
            BinaryExpression { NodeType: ExpressionType.OrElse } orElse => TranslateOrElse(orElse.Left, orElse.Right),
            UnaryExpression { NodeType: ExpressionType.Not } not => TranslateNot(not.Operand),

            // Special handling for bool constant as the filter expression (r => r.Bool)
            { } when node.Type == typeof(bool) && TryBindProperty(node, out var property) => GenerateEqual(property, value: true),

            // r => true: every record.
            ConstantExpression { Value: true } => new MatchAllQuery(),

            // r => false, also from a captured false: no record.
            ConstantExpression { Value: false } => new BoolQuery { MustNot = [new MatchAllQuery()] },

            MethodCallExpression methodCall => TranslateMethodCall(methodCall),

#pragma warning disable CA1508
            _ => throw new NotSupportedException("Elasticsearch does not support the following NodeType in filters: " + node?.NodeType)
#pragma warning restore CA1508
        };
    }

    private Query TranslateEqual(Expression left, Expression right, bool negated = false)
    {
        return TryBindProperty(left, out var property) && right is ConstantExpression { Value: var rightConstant }
            ? GenerateEqual(property, rightConstant, negated)
            : TryBindProperty(right, out property) && left is ConstantExpression { Value: var leftConstant }
                ? GenerateEqual(property, leftConstant, negated)
                : throw new NotSupportedException("Invalid equality/comparison.");
    }

    private Query GenerateEqual(PropertyModel property, object? value, bool negated = false)
    {
        RejectPropertyConverter(property, comparesNull: value is null);

        CompareDecimal(property, value);

        Query coreQuery = value is null
            ? new BoolQuery { MustNot = [ new ExistsQuery(property.StorageName) ] }
            : new TermQuery(property.StorageName, ToFieldValue(value));

        return negated
            ? new BoolQuery { MustNot = [coreQuery] }
            : coreQuery;
    }

    private Query TranslateComparison(BinaryExpression comparison)
    {
        return TryBindProperty(comparison.Left, out var property) && comparison.Right is ConstantExpression { Value: var rightConstant }
            ? GenerateComparison(comparison.NodeType, property, rightConstant)
            : TryBindProperty(comparison.Right, out property) && comparison.Left is ConstantExpression { Value: var leftConstant }
                ? GenerateComparison(comparison.NodeType, property, leftConstant)
                : throw new NotSupportedException("Comparison expression not supported by Elasticsearch.");
    }

    private Query GenerateComparison(ExpressionType nodeType, PropertyModel property, object? value)
    {
        RejectPropertyConverter(property);
        CompareDecimal(property, value, ordering: true);

        // A date with milliseconds, or Elasticsearch rounds the bound to the end of its second.
        value = DateText(value) ?? value;

        return nodeType switch
        {
            ExpressionType.GreaterThan => new UntypedRangeQuery(property.StorageName) { Gt = value },
            ExpressionType.GreaterThanOrEqual => new UntypedRangeQuery(property.StorageName) { Gte = value },
            ExpressionType.LessThan => new UntypedRangeQuery(property.StorageName) { Lt = value },
            ExpressionType.LessThanOrEqual => new UntypedRangeQuery(property.StorageName) { Lte = value },

            _ => throw new InvalidOperationException("Unreachable")
        };
    }

    private Query TranslateAndAlso(Expression left, Expression right)
    {
        var leftFilter = Translate(left);
        var rightFilter = Translate(right);

        return leftFilter && rightFilter;
    }

    private Query TranslateOrElse(Expression left, Expression right)
    {
        var leftFilter = Translate(left);
        var rightFilter = Translate(right);

        return leftFilter || rightFilter;
    }

    private Query TranslateNot(Expression expression)
    {
        var filter = Translate(expression);

        return !filter;
    }

    private Query TranslateMethodCall(MethodCallExpression methodCall)
    {
        if (TryMatchContains(methodCall, out var source, out var item))
        {
            return TranslateContains(source, item);
        }

        // Enumerable.Any() with a Contains predicate (r => r.Strings.Any(s => values.Contains(s))).
        if (methodCall is { Method.Name: nameof(Enumerable.Any), Arguments: [var anySource, LambdaExpression lambda] }
            && methodCall.Method.DeclaringType == typeof(Enumerable))
        {
            return TranslateAny(anySource, lambda);
        }

        throw new NotSupportedException($"Unsupported method call: {methodCall.Method.DeclaringType?.Name}.{methodCall.Method.Name}.");
    }

    private Query TranslateAny(Expression source, LambdaExpression lambda)
    {
        // r.Strings.Any(s => values.Contains(s)): a terms query matches a document when any element of the field is one of the values.
        if (!TryBindProperty(source, out var property)
            || lambda.Body is not MethodCallExpression containsCall
            || !TryMatchContains(containsCall, out var values, out var item)
            || item != lambda.Parameters[0])
        {
            throw new NotSupportedException("Unsupported method call: Enumerable.Any.");
        }

        RejectPropertyConverter(property);

        // The source serializer writes a byte[] as base64 text, so Elasticsearch has no element of it to compare.
        if (property.Type == typeof(byte[]))
        {
            throw new NotSupportedException(
                $"Any on the byte[] property '{property.ModelName}' is not supported: Elasticsearch stores a byte[] as base64 text, which has no elements to compare.");
        }

        var elements = (values switch
        {
            NewArrayExpression { NodeType: ExpressionType.NewArrayInit } newArray => newArray.Expressions.Select(e => e is ConstantExpression { Value: var value }
                ? value
                : throw new NotSupportedException("Inline array elements must be constants.")),

            // new int[2] holds default values, and the expression holds only its length.
            NewArrayExpression => throw new NotSupportedException(
                "Any with Contains over an array created with its length, such as new int[2], is not supported: create the array with its values."),
            ConstantExpression { Value: IEnumerable enumerable and not string } => enumerable.Cast<object?>(),
            _ => throw new NotSupportedException("Unsupported method call: Enumerable.Any.")
        }).ToList();

        // Elasticsearch does not index the null elements of a list, so no query finds a record by one.
        if (elements.Contains(null))
        {
            throw new NotSupportedException(
                "A null among the values of Any with Contains is not supported: Elasticsearch does not index the null elements of a list.");
        }

        return new TermsQuery(property.StorageName, new TermsQueryField(elements.Select(ToAnyElementValue).ToArray()));
    }

    private Query TranslateContains(Expression source, Expression item)
    {
        switch (source)
        {
            // Contains over field enumerable.
            case var _ when TryBindProperty(source, out var enumerableProperty):
            {
                if (item is not ConstantExpression constant)
                {
                    throw new NotSupportedException("Value must be a constant.");
                }

                RejectPropertyConverter(enumerableProperty);

                return new TermsQuery(enumerableProperty.StorageName, new TermsQueryField([ToListElementValue(constant.Value)]));
            }

            // Contains over inline enumerable.
            case NewArrayExpression newArray:
            {
                var elements = new object?[newArray.Expressions.Count];

                for (var i = 0; i < newArray.Expressions.Count; i++)
                {
                    if (newArray.Expressions[i] is not ConstantExpression { Value: var elementValue })
                    {
                        throw new NotSupportedException("Inline array elements must be constants.");
                    }

                    elements[i] = elementValue;
                }

                return ProcessInlineEnumerable(elements, item);
            }

            case ConstantExpression { Value: IEnumerable enumerable and not string }:
            {
                return ProcessInlineEnumerable(enumerable, item);
            }

            default:
                throw new NotSupportedException("Unsupported Contains filter.");
        }

        Query ProcessInlineEnumerable(IEnumerable elements, Expression item)
        {
            if (!TryBindProperty(item, out var property))
            {
                throw new NotSupportedException("Unsupported item type in Contains filter.");
            }

            RejectPropertyConverter(property);

            var values = new List<FieldValue>();

            foreach (var element in elements)
            {
                CompareDecimal(property, element);
                values.Add(ToFieldValue(element));
            }

            return new TermsQuery(property.StorageName, new TermsQueryField(values.ToArray()));
        }
    }

    /// <summary>
    /// Throws for a filter on a property with a <see cref="JsonConverterAttribute" />: the converter can store a text that the
    /// value of the filter is not, such as a <see cref="Guid" /> without hyphens, so the filter would find the wrong records.
    /// A converter of the source serializer writes the value of the filter too, so it does not throw. A comparison with
    /// <c>null</c> compares the presence of the field, so it does not throw, unless the converter handles <c>null</c> and can
    /// store a value for it. SemanticKernelConnectorCompatibility sends the value, as
    /// Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did.
    /// </summary>
    private void RejectPropertyConverter(PropertyModel property, bool comparesNull = false)
    {
        if (_semanticKernelConnectorCompatibility
            || property.PropertyInfo?.GetCustomAttributes(typeof(JsonConverterAttribute), inherit: true).FirstOrDefault() is not JsonConverterAttribute attribute)
        {
            return;
        }

        if (!comparesNull || HandlesNull(attribute, property.Type))
        {
            throw new NotSupportedException(
                $"A filter on the property '{property.ModelName}' is not supported: its [JsonConverter] can store a text that the value of the filter is not, so the filter could find the wrong records.");
        }
    }

    /// <summary>
    /// Gets a value indicating whether the converter of a <see cref="JsonConverterAttribute" /> handles <c>null</c>, and so
    /// can store a value for it. A converter whose <c>HandleNull</c> cannot be read counts as one that handles it.
    /// </summary>
    private static bool HandlesNull(JsonConverterAttribute attribute, Type type)
    {
        var converter = attribute.ConverterType is { } converterType
            ? Activator.CreateInstance(converterType) as JsonConverter
            : attribute.CreateConverter(type);
        if (converter is JsonConverterFactory factory)
        {
            converter = factory.CreateConverter(Nullable.GetUnderlyingType(type) ?? type, JsonSerializerOptions.Default);
        }

        return converter?.GetType().GetProperty("HandleNull")?.GetValue(converter) is not false;
    }

    /// <summary>
    /// Notes a comparison of a decimal property with a value, which needs the mapping. SemanticKernelConnectorCompatibility
    /// compares as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did, which maps a decimal as keyword: an equality or
    /// <c>Contains</c> throws, and an ordering compares text, so 10 is less than 9.5.
    /// </summary>
    private void CompareDecimal(PropertyModel property, object? value, bool ordering = false)
    {
        if (value is null || (Nullable.GetUnderlyingType(property.Type) ?? property.Type) != typeof(decimal))
        {
            return;
        }

        if (_semanticKernelConnectorCompatibility)
        {
            // 0.3.1 sent the bound of an ordering as it is, and its keyword field compared the text of the number.
            if (ordering)
            {
                return;
            }

            // The exception and the message of 0.3.1, whose request could not take a decimal value.
            throw new NotSupportedException("Unsupported value type 'Decimal'.");
        }

        if (!_decimalProperties.Contains(property))
        {
            _decimalProperties.Add(property);
        }
    }

    /// <summary>
    /// Gets a <see cref="DateTime"/> or a <see cref="DateTimeOffset"/> as text with milliseconds and its offset, or
    /// <see langword="null"/> for another value. Without milliseconds Elasticsearch takes the whole second for a term, and the
    /// end of the second for the bound of a range; a date field keeps milliseconds, so the ticks below them are dropped.
    /// </summary>
    private static string? DateText(object? value) => value switch
    {
        DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
        DateTime dateTime => dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffK", CultureInfo.InvariantCulture),
        _ => null
    };

    /// <summary>
    /// Gets the value to compare an element of a list field with. A list is indexed as keyword, so an element compares as the text
    /// the source serializer stored. The text of a date or a <see cref="decimal" /> can differ for equal values, with another
    /// offset or kind, or 8.50 for 8.5: they throw <see cref="NotSupportedException" />, as in
    /// Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1.
    /// </summary>
    private FieldValue ToListElementValue(object? value)
    {
        if (value is not (DateTime or DateTimeOffset or decimal))
        {
            return ToFieldValue(value);
        }

        // With the option, the exception and the message of 0.3.1, whose request could not take these values.
        throw new NotSupportedException(_semanticKernelConnectorCompatibility
            ? $"Unsupported value type '{value.GetType().Name}'."
            : $"A filter on the elements of a list of {value.GetType().Name} is not supported: Elasticsearch indexes a list as keyword, " +
              $"so an element compares as text, and the text of a {value.GetType().Name} can differ for equal values.");
    }

    /// <summary>
    /// Gets the value to compare an element of a list field with in <c>Any</c>. A <see cref="float" />, a <see cref="double" /> or
    /// a <see cref="ulong" /> compares as the text the source serializer stored too, which a number in the query does not give:
    /// 100.0 and 1E+20 for 100 and 1e20, the float 0.1 as the double nearest to it, and an ulong above long.MaxValue.
    /// <c>Contains</c> on a list keeps the numbers of Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1.
    /// </summary>
    private FieldValue ToAnyElementValue(object? value)
        => value is float or double or ulong ? SerializedText(value) : ToListElementValue(value);

    /// <summary>
    /// Gets the value to compare a field with. A date, a time, a <see cref="decimal" /> or a <see cref="Guid" /> is compared
    /// with the text the source serializer stores it as.
    /// </summary>
    private FieldValue ToFieldValue(object? value)
    {
        if (DateText(value) is { } date)
        {
            return FieldValue.String(date);
        }

        var serializeAsText = value is decimal or Guid;
#if NET
        serializeAsText |= value is DateOnly or TimeOnly;
#endif

        return serializeAsText ? SerializedText(value!) : FieldValue.FromValue(value);
    }

    // The text the source serializer writes for a value, which a keyword field stores.
    private FieldValue SerializedText(object value)
        => ElasticsearchSourceSerializer.SerializeToNode(_elasticsearchClientSettings, value) switch
        {
            JsonValue text when text.GetValueKind() is JsonValueKind.String => FieldValue.String(text.GetValue<string>()),
            JsonValue number when number.GetValueKind() is JsonValueKind.Number => FieldValue.String(number.ToJsonString()),
            _ => throw new NotSupportedException($"Unsupported value type '{value.GetType().Name}'.")
        };
}
