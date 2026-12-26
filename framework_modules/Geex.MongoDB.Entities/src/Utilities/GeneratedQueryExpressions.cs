using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Reflection;

namespace MongoDB.Entities;

/// <summary>供实体程序集中的 Geex 源生成器注册查询表达式.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedQueryExpressions
{
    private static readonly ConcurrentDictionary<(Type Type, string Name), LambdaExpression> Getters = new();

    /// <summary>由编译生成的模块初始化程序调用.</summary>
    public static void Register<TEntity, TValue>(Expression<Func<TEntity, TValue>> property,
        Expression<Func<TEntity, TValue>> getter) where TEntity : IEntityBase
    {
        if (property.Body is not MemberExpression { Member: PropertyInfo { GetMethod: { } method } } ||
            method.DeclaringType != typeof(TEntity) || !Getters.TryAdd((typeof(TEntity), method.Name), getter))
        {
            throw new InvalidOperationException($"Invalid or duplicate query property: {property}.");
        }
    }

    internal static LambdaExpression? Find(Type type, PropertyInfo property)
    {
        var method = property.GetMethod;
        if (method?.DeclaringType is { IsInterface: true } contract)
        {
            if (type.IsInterface || !contract.IsAssignableFrom(type)) return null;
            var mapping = type.GetInterfaceMap(contract);
            var index = Array.IndexOf(mapping.InterfaceMethods, method);
            if (index < 0) return null;
            method = mapping.TargetMethods[index];
        }

        return method?.DeclaringType is { } owner && Getters.TryGetValue((owner, method.Name), out var getter)
            ? getter : null;
    }
}
