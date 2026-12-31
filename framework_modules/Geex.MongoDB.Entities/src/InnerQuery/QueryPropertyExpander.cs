using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

using Geex.MongoDB.Entities.InnerQuery;
using BsonMemberMap = MongoDB.Bson.Serialization.BsonMemberMap;

namespace MongoDB.Entities.InnerQuery;

internal sealed class QueryPropertyExpander(Type documentType,
    Func<MemberExpression, BsonMemberMap, Expression>? readStored = null) : ExpressionVisitor
{
    private readonly HashSet<LambdaExpression> _active = [];

    protected override Expression VisitMember(MemberExpression node)
    {
        if (node.Member is not PropertyInfo { SetMethod: null } property ||
            node.Expression == null || !typeof(IEntityBase).IsAssignableFrom(node.Expression.Type))
        {
            return base.VisitMember(node);
        }

        // Captured objects are ordinary CLR values. Only expand members rooted at a query parameter.
        var receiver = node.Expression;
        while (receiver is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } cast)
            receiver = cast.Operand;
        if (receiver is not ParameterExpression) return base.VisitMember(node);

        var type = node.Expression.Type;
        if (type.IsInterface)
        {
            if (type.IsAssignableFrom(documentType)) type = documentType;
            else if (DB.InterfaceCache.TryGetValue(type, out var mapping)) type = mapping.ClassType;
        }

        if (QueryablePropertyVisitor.GetMappedProperty(type, property) is { } mapped)
            return mapped.IsReadOnly && readStored != null ? readStored(node, mapped) : node;
        var getter = GeneratedQueryExpressions.Find(type, property);
        if (getter == null || getter.ReturnType != node.Type)
        {
            throw new NotSupportedException(
                $"Cannot translate unmapped property '{type.FullName}.{property.Name}'. " +
                "Check the getter and Geex.Analyzer in the entity project.");
        }
        if (!_active.Add(getter))
            throw new NotSupportedException($"Circular query property '{type.FullName}.{property.Name}'.");

        try
        {
            var parameter = getter.Parameters[0];
            var target = parameter.Type.IsAssignableFrom(node.Expression.Type)
                ? node.Expression
                : Expression.Convert(node.Expression, parameter.Type);
            return Visit(new Substitute(parameter, target).Visit(getter.Body));
        }
        finally
        {
            _active.Remove(getter);
        }
    }

    private sealed class Substitute(ParameterExpression parameter, Expression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? target : node;
    }
}
