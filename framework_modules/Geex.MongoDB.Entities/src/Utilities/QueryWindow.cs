using System;
using System.Linq;
using System.Linq.Expressions;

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
