using System;
using System.Linq;
using System.Linq.Expressions;

namespace MongoDB.Entities.Utilities;

public class StandardizeQueryExpressionVisitor : ExpressionVisitor
{
    internal static bool HasExplicitDefault(MethodCallExpression call) =>
        call.Method.DeclaringType == typeof(Queryable) &&
        call.Method.Name is Q.FirstOrDefault or Q.SingleOrDefault &&
        call.Arguments.Count > 1 && call.Method.GetParameters()[^1].ParameterType == call.Type;

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        node = (MethodCallExpression)base.VisitMethodCall(node);
        if (node.Method.DeclaringType != typeof(Queryable)) return node;

        var source = node.Arguments[0];
        var argument = node.Arguments.Count > 1 ? node.Arguments[1] : null;
        switch (node.Method.Name)
        {
            case Q.Skip when argument is ConstantExpression { Value: int count } && count <= 0:
                return source;

            case Q.Count or Q.LongCount or Q.Any when argument != null:
                var types = node.Method.GetGenericArguments();
                source = Expression.Call(typeof(Queryable), Q.Where, types, source, argument);
                if (node.Method.Name == Q.Any)
                    source = Expression.Call(typeof(Queryable), Q.Take, types, source, Expression.Constant(1));
                return Expression.Call(typeof(Queryable), node.Method.Name, types, source);

            case Q.First or Q.FirstOrDefault or Q.Single or Q.SingleOrDefault:
                var elementTypes = node.Method.GetGenericArguments();
                var hasDefault = HasExplicitDefault(node);
                if (node.Arguments.Count > (hasDefault ? 2 : 1))
                    source = Expression.Call(typeof(Queryable), Q.Where, elementTypes, source, argument!);

                var limit = node.Method.Name is Q.Single or Q.SingleOrDefault ? 2 : 1;
                var window = Expression.Call(typeof(Queryable), Q.Take, elementTypes, source, Expression.Constant(limit));
                return hasDefault
                    ? Expression.Call(typeof(Queryable), node.Method.Name, elementTypes, window, node.Arguments[^1])
                    : Expression.Call(typeof(Queryable), node.Method.Name, elementTypes, window);

            case Q.Sum or Q.Min or Q.Max or Q.Average
                when argument is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression selector }:
                var projection = Expression.Call(typeof(Queryable), Q.Select,
                    [selector.Parameters[0].Type, selector.ReturnType], source, argument);
                // Min/Max remain generic after projection. Sum/Average bind a numeric overload.
                Type[] arguments = node.Method.Name is Q.Min or Q.Max ? [selector.ReturnType] : [];
                return Expression.Call(typeof(Queryable), node.Method.Name, arguments, projection);

            default:
                return node;
        }
    }
}
