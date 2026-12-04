using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.QueryDsl;

using Microsoft.Extensions.VectorData.ProviderServices;
using Microsoft.Extensions.VectorData.ProviderServices.Filter;

namespace Elastic.Elasticsearch.VectorData;

internal sealed class ElasticsearchFilterTranslator :
    FilterTranslatorBase
{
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
            { } when node.Type == typeof(bool) && TryBindProperty(node, out var property) => GenerateEqual(property.StorageName, value: true),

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
            ? GenerateEqual(property.StorageName, rightConstant, negated)
            : TryBindProperty(right, out property) && left is ConstantExpression { Value: var leftConstant }
                ? GenerateEqual(property.StorageName, leftConstant, negated)
                : throw new NotSupportedException("Invalid equality/comparison.");
    }

    private static Query GenerateEqual(string propertyStorageName, object? value, bool negated = false)
    {
        Query coreQuery = value is null
            ? new BoolQuery { MustNot = [ new ExistsQuery(propertyStorageName) ] }
            : new TermQuery(propertyStorageName, FieldValue.FromValue(value));

        return negated
            ? new BoolQuery { MustNot = [coreQuery] }
            : coreQuery;
    }

    private Query TranslateComparison(BinaryExpression comparison)
    {
        return TryBindProperty(comparison.Left, out var property) && comparison.Right is ConstantExpression { Value: var rightConstant }
            ? GenerateComparison(comparison.NodeType, property.StorageName, rightConstant)
            : TryBindProperty(comparison.Right, out property) && comparison.Left is ConstantExpression { Value: var leftConstant }
                ? GenerateComparison(comparison.NodeType, property.StorageName, leftConstant)
                : throw new NotSupportedException("Comparison expression not supported by Elasticsearch.");
    }

    private static Query GenerateComparison(ExpressionType nodeType, string propertyStorageName, object? value)
    {
        return nodeType switch
        {
            ExpressionType.GreaterThan => new UntypedRangeQuery(propertyStorageName) { Gt = value },
            ExpressionType.GreaterThanOrEqual => new UntypedRangeQuery(propertyStorageName) { Gte = value },
            ExpressionType.LessThan => new UntypedRangeQuery(propertyStorageName) { Lt = value },
            ExpressionType.LessThanOrEqual => new UntypedRangeQuery(propertyStorageName) { Lte = value },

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
        return TryMatchContains(methodCall, out var source, out var item)
            ? TranslateContains(source, item)
            : throw new NotSupportedException($"Unsupported method call: {methodCall.Method.DeclaringType?.Name}.{methodCall.Method.Name}.");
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

                return new TermsQuery(enumerableProperty.StorageName, new TermsQueryField([FieldValue.FromValue(constant.Value)]));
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

            var values = new List<FieldValue>();

            foreach (var element in elements)
            {
                values.Add(FieldValue.FromValue(element));
            }

            return new TermsQuery(property.StorageName, new TermsQueryField(values.ToArray()));
        }
    }
}
