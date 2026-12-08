using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Elastic.Transport.Extensions;

using Microsoft.Extensions.VectorData.ProviderServices;
using Microsoft.Extensions.VectorData.ProviderServices.Filter;

namespace Elastic.Elasticsearch.VectorData;

internal sealed class ElasticsearchFilterTranslator :
    FilterTranslatorBase
{
    private readonly IElasticsearchClientSettings _elasticsearchClientSettings;

    public ElasticsearchFilterTranslator(IElasticsearchClientSettings elasticsearchClientSettings)
    {
        _elasticsearchClientSettings = elasticsearchClientSettings;
    }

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
        return TryBindProperty(left, out var property) && TryGetConstant(right, out var rightConstant)
            ? GenerateEqual(property, rightConstant, negated)
            : TryBindProperty(right, out property) && TryGetConstant(left, out var leftConstant)
                ? GenerateEqual(property, leftConstant, negated)
                : throw new NotSupportedException("Invalid equality/comparison.");
    }

    private Query GenerateEqual(PropertyModel property, object? value, bool negated = false)
    {
        RejectNotIndexed(property);
        RejectPropertyConverter(property, comparesNull: value is null);

        var coreQuery = value switch
        {
            null => new BoolQuery { MustNot = [ new ExistsQuery(FieldName(property)) ] },
            DateTime or DateTimeOffset => GenerateDateQuery(ExpressionType.Equal, property, value),
            _ => new TermQuery(FieldName(property), ToFieldValue(property, value))
        };

        return negated
            ? new BoolQuery { MustNot = [coreQuery] }
            : coreQuery;
    }

    private Query TranslateComparison(BinaryExpression comparison)
    {
        if (TryBindProperty(comparison.Left, out var property) && TryGetConstant(comparison.Right, out var rightConstant))
        {
            return GenerateComparison(comparison.NodeType, property, rightConstant);
        }

        // The value on the left: 7 < r.Count is r.Count > 7.
        if (TryBindProperty(comparison.Right, out property) && TryGetConstant(comparison.Left, out var leftConstant))
        {
            var mirrored = comparison.NodeType switch
            {
                ExpressionType.GreaterThan => ExpressionType.LessThan,
                ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
                ExpressionType.LessThan => ExpressionType.GreaterThan,
                ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
                _ => throw new InvalidOperationException("Unreachable")
            };

            return GenerateComparison(mirrored, property, leftConstant);
        }

        throw new NotSupportedException("Comparison expression not supported by Elasticsearch.");
    }

    private Query GenerateComparison(ExpressionType nodeType, PropertyModel property, object? value)
    {
        RejectNotIndexed(property);
        RejectPropertyConverter(property);

        if (property is KeyPropertyModel)
        {
            throw new NotSupportedException(
                $"A range on the key property '{property.ModelName}' is not supported: the key is the _id of the document, which Elasticsearch does not compare by range. Use == or Contains.");
        }

        // A comparison with null is false in C#: no record. A range without bounds would take every record with the field.
        if (value is null)
        {
            return new BoolQuery { MustNot = [new MatchAllQuery()] };
        }

        if (value is DateTime or DateTimeOffset)
        {
            return GenerateDateQuery(nodeType, property, value);
        }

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

        RejectNotIndexed(property);
        RejectPropertyConverter(property);

        // The source serializer writes a byte[] as base64 text, so Elasticsearch has no element of it to compare.
        if (property.Type == typeof(byte[]))
        {
            throw new NotSupportedException(
                $"Any on the byte[] property '{property.ModelName}' is not supported: Elasticsearch stores a byte[] as base64 text, which has no elements to compare.");
        }

        var elements = (values switch
        {
            NewArrayExpression { NodeType: ExpressionType.NewArrayInit } newArray => newArray.Expressions.Select(e => TryGetConstant(e, out var value)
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
                if (!TryGetConstant(item, out var value))
                {
                    throw new NotSupportedException("Value must be a constant.");
                }

                RejectNotIndexed(enumerableProperty);
                RejectPropertyConverter(enumerableProperty);

                return new TermsQuery(enumerableProperty.StorageName, new TermsQueryField([ToListElementValue(value)]));
            }

            // Contains over inline enumerable.
            case NewArrayExpression newArray:
            {
                var elements = new object?[newArray.Expressions.Count];

                for (var i = 0; i < newArray.Expressions.Count; i++)
                {
                    if (!TryGetConstant(newArray.Expressions[i], out var elementValue))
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

            RejectNotIndexed(property);
            RejectPropertyConverter(property);

            var elementList = elements.Cast<object?>().ToList();

            // A date compares as a range of its millisecond, which a terms query does not take.
            if (elementList.Exists(element => element is DateTime or DateTimeOffset))
            {
                return new BoolQuery { Should = elementList.Select(element => GenerateEqual(property, element)).ToArray(), MinimumShouldMatch = 1 };
            }

            var values = elementList.Where(element => element is not null).Select(element => ToFieldValue(property, element!)).ToArray();
            Query terms = new TermsQuery(FieldName(property), new TermsQueryField(values));
            if (!elementList.Contains(null))
            {
                return terms;
            }

            // null is the records without the field, which a terms query does not take: Elasticsearch answers 400 for it.
            Query missing = new BoolQuery { MustNot = [new ExistsQuery(FieldName(property))] };

            return values.Length == 0
                ? missing
                : new BoolQuery { Should = [terms, missing], MinimumShouldMatch = 1 };
        }
    }

    // The key of a record is the _id of its document, which has no field for it.
    private static string FieldName(PropertyModel property) => property is KeyPropertyModel ? "_id" : property.StorageName;

    // The value of the key is the id the connector writes for it.
    private FieldValue ToFieldValue(PropertyModel property, object value)
        => property is KeyPropertyModel ? FieldValue.String(ElasticsearchKeyMapping.KeyToElasticsearchId(value)) : ToFieldValue(value);

    /// <summary>
    /// Gets the value of a constant, also of one converted to its nullable type, as C# writes a value compared with a nullable
    /// property (<c>r => r.NullableCount == 7</c>) or an element of an array of a nullable type.
    /// </summary>
    private static bool TryGetConstant(Expression expression, out object? value)
    {
        switch (expression)
        {
            case ConstantExpression constant:
                value = constant.Value;
                return true;

            case UnaryExpression { NodeType: ExpressionType.Convert, Operand: ConstantExpression constant } convert
                when Nullable.GetUnderlyingType(convert.Type) == constant.Type:
                value = constant.Value;
                return true;

            default:
                value = null;
                return false;
        }
    }

    /// <summary>
    /// Throws for a filter on a data property with neither <c>IsIndexed</c> nor <c>IsFullTextIndexed</c>: the index maps it as a
    /// keyword that is not indexed, whatever its type, so Elasticsearch would compare text, or find nothing.
    /// </summary>
    private static void RejectNotIndexed(PropertyModel property)
    {
        if (property is DataPropertyModel { IsIndexed: false, IsFullTextIndexed: false })
        {
            throw new NotSupportedException(
                $"A filter on the data property '{property.ModelName}' is not supported: set IsIndexed on it, so the index maps it with its type and can compare it.");
        }
    }

    /// <summary>
    /// Throws for a filter on a property with a <see cref="JsonConverterAttribute" />: the converter can store a text that the
    /// value of the filter is not, such as a <see cref="Guid" /> without hyphens, so the filter would find the wrong records.
    /// A converter of the source serializer writes the value of the filter too, so it does not throw. A comparison with
    /// <c>null</c> compares the presence of the field, so it does not throw, unless the converter handles <c>null</c> and can
    /// store a value for it.
    /// </summary>
    private static void RejectPropertyConverter(PropertyModel property, bool comparesNull = false)
    {
        if (property.PropertyInfo?.GetCustomAttributes(typeof(JsonConverterAttribute), inherit: true).FirstOrDefault() is not JsonConverterAttribute attribute)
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
    /// Compares a date field with a <see cref="DateTime" /> or a <see cref="DateTimeOffset" /> to the precision of the text the
    /// date is written as. Elasticsearch fills the parts a bound leaves out with their least value for gte and lt, and with their
    /// greatest for gt and lte. A text that changes from one millisecond to the next keeps milliseconds, even where it leaves
    /// them out for a whole second, as System.Text.Json does: the comparison is a range from the start of a millisecond, with
    /// gte and lt only, and the ticks below a millisecond do not count, as a date field does not keep them. A text that does not
    /// change, such as a converter that writes seconds, has a coarser unit: the comparison takes the unit of the text, as the
    /// document stores it, so an equality is gte and lte on the text.
    /// </summary>
    private Query GenerateDateQuery(ExpressionType nodeType, PropertyModel property, object value)
    {
        // The start of the millisecond of the value, and of the next one. The greatest date has no next millisecond: the next one
        // stops at its own, so the text does not change and the bounds take the unit of the text.
        object millisecond;
        object next;
        switch (value)
        {
            case DateTimeOffset dateTimeOffset:
            {
                var toNext = TimeSpan.TicksPerMillisecond - (dateTimeOffset.Ticks % TimeSpan.TicksPerMillisecond);
                millisecond = dateTimeOffset.AddTicks(toNext - TimeSpan.TicksPerMillisecond);
                next = Math.Min(DateTime.MaxValue.Ticks - dateTimeOffset.Ticks, DateTime.MaxValue.Ticks - dateTimeOffset.UtcTicks) < toNext
                    ? millisecond
                    : dateTimeOffset.AddTicks(toNext);
                break;
            }

            case DateTime dateTime:
            {
                var toNext = TimeSpan.TicksPerMillisecond - (dateTime.Ticks % TimeSpan.TicksPerMillisecond);
                millisecond = dateTime.AddTicks(toNext - TimeSpan.TicksPerMillisecond);
                next = DateTime.MaxValue.Ticks - dateTime.Ticks < toNext ? millisecond : dateTime.AddTicks(toNext);
                break;
            }

            default:
                throw new InvalidOperationException("Unreachable");
        }

        var field = new Field(property.StorageName);
        var text = DateBound(millisecond, property.Type);
        var nextText = DateBound(next, property.Type);
        if (text == nextText)
        {
            return nodeType switch
            {
                ExpressionType.Equal => new DateRangeQuery(field) { Gte = text, Lte = text },
                ExpressionType.GreaterThan => new DateRangeQuery(field) { Gt = text },
                ExpressionType.GreaterThanOrEqual => new DateRangeQuery(field) { Gte = text },
                ExpressionType.LessThan => new DateRangeQuery(field) { Lt = text },
                ExpressionType.LessThanOrEqual => new DateRangeQuery(field) { Lte = text },
                _ => throw new InvalidOperationException("Unreachable")
            };
        }

        return nodeType switch
        {
            ExpressionType.Equal => new DateRangeQuery(field) { Gte = text, Lt = nextText },
            ExpressionType.GreaterThan => new DateRangeQuery(field) { Gte = nextText },
            ExpressionType.GreaterThanOrEqual => new DateRangeQuery(field) { Gte = text },
            ExpressionType.LessThan => new DateRangeQuery(field) { Lt = text },
            ExpressionType.LessThanOrEqual => new DateRangeQuery(field) { Lt = nextText },
            _ => throw new InvalidOperationException("Unreachable")
        };
    }

    /// <summary>
    /// Gets the bound of a date range as the text of a date. A converter of the source serializer for the type writes the text,
    /// as the document stores it. Without one, the text has milliseconds and the offset: a <see cref="DateTime" /> of the kind
    /// Unspecified counts as UTC, and one of the kind Local has its offset. The bound goes with the request, not through the source
    /// serializer, so a converter of <see cref="string" /> there does not change it.
    /// </summary>
    private string DateBound(object value, Type propertyType)
    {
        if (!HasDateConverter(propertyType))
        {
            return value switch
            {
                DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
                DateTime dateTime => dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffK", CultureInfo.InvariantCulture),
                _ => throw new InvalidOperationException("Unreachable")
            };
        }

        var node = _elasticsearchClientSettings.SourceSerializer.TryGetJsonSerializerOptions(out var options)
            ? JsonSerializer.SerializeToNode(value, propertyType, options)
            : ElasticsearchSourceSerializer.SerializeToNode(_elasticsearchClientSettings, value);

        return node switch
        {
            JsonValue text when text.GetValueKind() is JsonValueKind.String => text.GetValue<string>(),
            JsonValue number when number.GetValueKind() is JsonValueKind.Number => number.ToJsonString(),
            _ => throw new NotSupportedException(
                $"A filter on a {value.GetType().Name} is not supported: the converter of the source serializer writes it as neither a text nor a number.")
        };
    }

    /// <summary>
    /// Gets a value indicating whether the source serializer has a converter of its own for the type of a date property, or for
    /// the type under a nullable one: one that System.Text.Json does not provide, or a source serializer that is not
    /// System.Text.Json.
    /// </summary>
    private bool HasDateConverter(Type propertyType)
    {
        if (!_elasticsearchClientSettings.SourceSerializer.TryGetJsonSerializerOptions(out var options))
        {
            return true;
        }

        var underlyingType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        return options.GetConverter(propertyType).GetType().Assembly != typeof(JsonSerializer).Assembly
            || options.GetConverter(underlyingType).GetType().Assembly != typeof(JsonSerializer).Assembly;
    }

    /// <summary>
    /// Gets the value to compare an element of a list field with. A list is indexed as keyword, so an element compares as the text
    /// the source serializer stored. The text of a date or a <see cref="decimal" /> can differ for equal values, with another
    /// offset or kind, or 8.50 for 8.5: they throw <see cref="NotSupportedException" />.
    /// </summary>
    private FieldValue ToListElementValue(object? value)
    {
        if (value is not (DateTime or DateTimeOffset or decimal))
        {
            return ToFieldValue(value);
        }

        throw new NotSupportedException(
            $"A filter on the elements of a list of {value.GetType().Name} is not supported: Elasticsearch indexes a list as keyword, " +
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
    /// Gets the value to compare a field with. A <c>DateOnly</c>, a <c>TimeOnly</c> or a <see cref="Guid" /> is compared with the
    /// text the source serializer stores it as, and a <see cref="decimal" /> with its number.
    /// </summary>
    private FieldValue ToFieldValue(object? value)
    {
        // A decimal is a double field, which compares the number.
        if (value is decimal number)
        {
            return FieldValue.Double((double)number);
        }

        var serializeAsText = value is Guid;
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
