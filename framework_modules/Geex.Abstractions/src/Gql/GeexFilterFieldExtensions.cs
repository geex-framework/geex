using System;
using System.Linq.Expressions;
using System.Reflection;

using HotChocolate.Data.Filters;

namespace HotChocolate.Types;

/// <summary>为 Geex 的 GraphQL 列表声明显式后置筛选.</summary>
public static class GeexFilterFieldExtensions
{
    internal const string PostFilterProperty = "Geex.PostFilterProperty";

    /// <summary>在受限的候选集上读取属性并筛选, 再计算总数和分页.</summary>
    public static IFilterFieldDescriptor PostFilterField<T, TValue>(
        this IFilterInputTypeDescriptor<T> descriptor,
        Expression<Func<T, TValue>> property)
    {
        if (property.Body is not MemberExpression { Member: PropertyInfo member } access ||
            access.Expression != property.Parameters[0])
        {
            throw new ArgumentException("PostFilterField requires a direct property selector.", nameof(property));
        }

        descriptor.Extend().Definition.ContextData[PostFilterProperty] = true;
        var field = descriptor.Field(property);
        field.Extend().Definition.ContextData[PostFilterProperty] = member;
        return field;
    }
}
