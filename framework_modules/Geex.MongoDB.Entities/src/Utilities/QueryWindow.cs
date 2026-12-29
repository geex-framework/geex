using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Entities.InnerQuery;

namespace MongoDB.Entities.Utilities;

internal static class QueryWindow
{
    // MongoDB requires a positive limit. Only the input to the remaining operators is empty.
    internal static (IQueryProvider Provider, Expression Expression)? FromEmptySource(Expression expression)
    {
        if (expression is not MethodCallExpression call || call.Method.DeclaringType != typeof(Queryable))
            return null;

        if (call is { Method.Name: Q.Take, Arguments: [_, ConstantExpression { Value: int count }] } && count <= 0)
        {
            var empty = Array.CreateInstance(call.Method.GetGenericArguments()[0], 0).AsQueryable();
            return (empty.Provider, empty.Expression);
        }

        if (FromEmptySource(call.Arguments[0]) is not { } source) return null;
        return (source.Provider, WithSource(call, source.Expression));
    }

    private static bool IsSort(MethodCallExpression stage) => stage.Method.Name is
        nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) or
        nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending);

    // MongoDB's simple collation sorts UTF-8 bytes. Unicode scalar order matches it even
    // for supplementary characters, which do not sort like ordinal UTF-16 code units.
    private static readonly IComparer<string?> BinaryOrder = Comparer<string?>.Create((left, right) =>
    {
        if (left is null || right is null) return string.CompareOrdinal(left, right);
        var x = left.EnumerateRunes();
        var y = right.EnumerateRunes();
        while (x.MoveNext())
        {
            if (!y.MoveNext()) return 1;
            var comparison = x.Current.CompareTo(y.Current);
            if (comparison != 0) return comparison;
        }
        return y.MoveNext() ? -1 : 0;
    });

    internal static List<T> Merge<T>(Expression expression, Expression prefix, IQueryable<T> matches, IQueryable<T> persisted)
        where T : IEntityBase
    {
        Action<T, BsonDocument>? readKeys = null;
        var expander = new QueryPropertyExpander(typeof(T), BindStoredKey);
        var merge = Visit(expression, false);
        var rows = readKeys != null && persisted.Provider is MongoAggregationQueryProvider<T> mongo
            ? mongo.Execute<IEnumerable<T>>(persisted.Expression, readKeys)
            : persisted.ToList();
        var candidates = matches.AsEnumerable().Concat(rows).AsQueryable();
        var merged = merge.ReplaceSource(candidates, ReplaceType.OriginSource);
        return candidates.Provider.CreateQuery<T>(merged).ToList();

        // A read-only member has no setter for the stored key. Keep just its value from
        // the same cursor, scoped to this merge. Only local rows use the CLR getter.
        Expression BindStoredKey(MemberExpression member, BsonMemberMap map)
        {
            var keys = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance);
            readKeys += (row, document) =>
            {
                using var reader = new BsonDocumentReader(document);
                reader.ReadStartDocument();
                keys[row] = reader.FindElement(map.ElementName)
                    ? map.GetSerializer().Deserialize(BsonDeserializationContext.CreateRoot(reader))
                    : map.DefaultValue;
            };
            Func<object, object?> key = row => keys.TryGetValue(row, out var stored) ? stored : map.Getter(row);
            return Expression.Convert(Expression.Invoke(Expression.Constant(key), member.Expression!), member.Type);
        }

        Expression Visit(Expression stage, bool filtered)
        {
            if (stage is not MethodCallExpression call || call.Method.DeclaringType != typeof(Queryable))
                return stage;

            // Each branch applied its own filters before paging. A stored BSON value can differ
            // from its CLR getter, so only filters after the window belong on the merged rows.
            filtered |= stage == prefix;
            var source = Visit(call.Arguments[0], filtered);
            if (filtered && call.Method.Name == Q.Where) return source;
            if (IsSort(call))
            {
                var key = expander.Visit(call.Arguments[1]);
                if (call.Arguments.Count == 2 && call.Method.GetGenericArguments()[1] == typeof(string))
                    return Expression.Call(typeof(Queryable), call.Method.Name, call.Method.GetGenericArguments(),
                        source, key, Expression.Constant(BinaryOrder));
                return call.Update(null, [source, key, .. call.Arguments.Skip(2)]);
            }

            return source == call.Arguments[0] ? call : WithSource(call, source);
        }
    }

    // A tracked row can enter or leave the page. Exclude tracked IDs before bounding
    // the database prefix, and apply the actual offset only to the combined sequence.
    internal static (Expression Prefix, int? Limit) BeforeMerge(Expression source)
    {
        var stages = new Stack<MethodCallExpression>();
        for (var stage = source; stage is MethodCallExpression call && call.Method.DeclaringType == typeof(Queryable); stage = call.Arguments[0])
            stages.Push(call);

        Expression? prefix = null;
        long skipped = 0;
        foreach (var stage in stages)
        {
            if (stage.Method.Name is not (Q.Skip or Q.Take))
            {
                if (prefix != null) break;
                continue;
            }
            prefix ??= stage.Arguments[0];
            if (stage.Arguments[1] is not ConstantExpression { Value: int count }) break;
            if (stage.Method.Name == Q.Take)
                return (prefix, skipped + count <= int.MaxValue ? (int)(skipped + count) : null);
            skipped += count;
        }
        return (prefix ?? source, null);
    }

    internal static Expression PrepareTerminal(Expression expression)
    {
        expression = PushBeforeProjection(expression);
        while (expression is MethodCallExpression
               { Method.Name: Q.Count or Q.LongCount or Q.Any, Arguments: [MethodCallExpression { Method.Name: Q.Select } select] } terminal
               && terminal.Method.DeclaringType == typeof(Queryable) && select.Method.DeclaringType == typeof(Queryable))
        {
            expression = Expression.Call(typeof(Queryable), terminal.Method.Name,
                [select.Method.GetGenericArguments()[0]], select.Arguments[0]);
        }
        return expression;
    }

    internal static Expression PushBeforeProjection(Expression expression)
    {
        if (expression is not MethodCallExpression call || call.Method.DeclaringType != typeof(Queryable))
            return expression;

        var source = PushBeforeProjection(call.Arguments[0]);
        if (call is { Method.Name: Q.Skip or Q.Take, Arguments: [_, ConstantExpression { Value: int }] })
            return ApplyWindow(source, call);

        return source == call.Arguments[0] ? call : WithSource(call, source);
    }

    private static Expression ApplyWindow(Expression source, MethodCallExpression window)
    {
        // Indexed selectors depend on their original offsets. SelectMany can change cardinality.
        if (source is MethodCallExpression
            {
                Method.Name: Q.Select,
                Arguments: [var input, UnaryExpression { Operand: LambdaExpression { Parameters.Count: 1 } }]
            } select && select.Method.DeclaringType == typeof(Queryable))
        {
            var page = Expression.Call(typeof(Queryable), window.Method.Name,
                [select.Method.GetGenericArguments()[0]], input, window.Arguments[1]);
            return WithSource(select, ApplyWindow(input, page));
        }

        return source == window.Arguments[0] ? window : WithSource(window, source);
    }

    private static MethodCallExpression WithSource(MethodCallExpression call, Expression source) =>
        call.Update(null, call.Arguments.Skip(1).Prepend(source));
}
