using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using BsonClassMap = MongoDB.Bson.Serialization.BsonClassMap;
using BsonMemberMap = MongoDB.Bson.Serialization.BsonMemberMap;
using MongoDB.Entities;

namespace Geex.MongoDB.Entities.InnerQuery
{
    public class QueryablePropertyVisitor(ParameterExpression parameter) : ExpressionVisitor
    {
        public HashSet<PropertyInfo> Properties { get; } = new HashSet<PropertyInfo>();

        internal static BsonMemberMap? GetMappedProperty(Type? type, PropertyInfo property)
        {
            if (type == null || !typeof(IEntityBase).IsAssignableFrom(type)) return null;
            if (type.IsInterface)
            {
                if (!DB.InterfaceCache.TryGetValue(type, out var mapping)) return null;
                type = mapping.ClassType;
            }

            // 接口缓存用于定位实现类型. 字段及其存储名称以驱动最终注册的映射为准.
            return BsonClassMap.LookupClassMap(type).AllMemberMaps
                .FirstOrDefault(member => member.MemberName == property.Name && member.MemberType == property.PropertyType);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            // 检查是否是直接访问参数的属性
            if (node.Expression == parameter)
            {
                if (node.Member is PropertyInfo property && (property.SetMethod?.IsSpecialName == true || GetMappedProperty(parameter.Type, property) != null))
                {
                    Properties.AddIfNotContains(property);
                }
                else
                {
                    throw new NotSupportedException($"Project fields must be pure property, incorrect field: [{node.Member.DeclaringType?.FullName ?? node.ToString()}.{node.Member.Name}]");
                }
            }

            return base.VisitMember(node);
        }
    }
}
