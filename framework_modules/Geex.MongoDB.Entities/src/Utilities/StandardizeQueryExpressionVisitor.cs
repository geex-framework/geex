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
        if (node.Method.DeclaringType == typeof(Queryable))
        {
            var source = Visit(node.Arguments[0]);
            var predicate = node.Arguments.Count > 1 ? Visit(node.Arguments[1]) : null;

            switch (node.Method.Name)
            {
                case Q.Skip when predicate is ConstantExpression { Value: int count } && count <= 0:
                    return source;
                case "Count":
                case "LongCount":
                    if (predicate != null)
                    {
                        var whereCall = Expression.Call(
                            typeof(Queryable),
                            "Where",
                            node.Method.GetGenericArguments(),
                            source,
                            predicate
                        );
                        return Expression.Call(
                            typeof(Queryable),
                            node.Method.Name,
                            node.Method.GetGenericArguments(),
                            whereCall
                        );
                    }
                    break;

                case "Any":
                    if (predicate != null)
                    {
                        var whereCall = Expression.Call(
                            typeof(Queryable),
                            "Where",
                            node.Method.GetGenericArguments(),
                            source,
                            predicate
                        );
                        var takeCall = Expression.Call(
                            typeof(Queryable),
                            "Take",
                            node.Method.GetGenericArguments(),
                            whereCall,
                            Expression.Constant(1)
                        );
                        return Expression.Call(
                            typeof(Queryable),
                            node.Method.Name,
                            node.Method.GetGenericArguments(),
                            takeCall
                        );
                    }
                    break;
                case Q.First:
                case Q.FirstOrDefault:
                case Q.Single:
                case Q.SingleOrDefault:
                    var types = node.Method.GetGenericArguments();
                    var hasDefault = HasExplicitDefault(node);
                    if (node.Arguments.Count > (hasDefault ? 2 : 1))
                        source = Expression.Call(typeof(Queryable), Q.Where, types, source, predicate!);

                    var limit = node.Method.Name is Q.Single or Q.SingleOrDefault ? 2 : 1;
                    var window = Expression.Call(typeof(Queryable), Q.Take, types, source, Expression.Constant(limit));
                    if (!hasDefault)
                        return Expression.Call(typeof(Queryable), node.Method.Name, types, window);

                    var fallback = node.Arguments.Count == 2 ? predicate! : Visit(node.Arguments[2]);
                    return Expression.Call(typeof(Queryable), node.Method.Name, types, window, fallback);

                case "Sum":
                case "Min":
                case "Max":
                case "Average":
                    if (predicate != null)
                    {
                        var funcArgs = predicate.Type.GetGenericArguments()[0];
                        var selectArgs = funcArgs.GetGenericArguments();
                        var entityType = selectArgs[0];
                        var resultType = selectArgs[1];
                        var selectCall = Expression.Call(
                            typeof(Queryable),
                            "Select",
                            new Type[] { entityType, resultType },
                            source,
                            predicate
                        );
                        return Expression.Call(
                            typeof(Queryable),
                            node.Method.Name,
                            new Type[] {  },
                            selectCall
                        );
                    }
                    break;
            }
        }
        return base.VisitMethodCall(node);
    }
}
