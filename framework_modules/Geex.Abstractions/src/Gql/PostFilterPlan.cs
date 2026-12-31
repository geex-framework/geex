using System.Collections.Generic;
using System.Reflection;

using HotChocolate.Data.Filters;
using HotChocolate.Language;
using HotChocolate.Types;

namespace Geex.Gql;

internal sealed class PostFilterPlan
{
    private readonly HashSet<PropertyInfo> _properties = [];

    public IReadOnlyCollection<PropertyInfo> Properties => _properties;
    public IValueNode? Database { get; private set; }
    public IValueNode? InMemory { get; private set; }

    public static PostFilterPlan? Create(IFilterInputType type, IValueNode filter)
    {
        if (filter is not ObjectValueNode value)
        {
            return null;
        }

        var plan = new PostFilterPlan();
        (plan.Database, plan.InMemory) = plan.Split(type, value);
        return plan.InMemory == null ? null : plan;
    }

    private (ObjectValueNode? Database, ObjectValueNode? InMemory) Split(IFilterInputType type, ObjectValueNode value)
    {
        List<ObjectFieldNode> database = [];
        List<ObjectFieldNode> inMemory = [];
        foreach (var field in value.Fields)
        {
            var name = field.Name.Value;
            if (name is "and" or "or" && field.Value is ListValueNode or ObjectValueNode)
            {
                // GraphQL 列表参数允许以单个对象传入, 此时字面量仍是 ObjectValueNode.
                var list = field.Value as ListValueNode ?? new ListValueNode(field.Value);
                List<IValueNode> before = [];
                List<IValueNode> after = [];
                foreach (var item in list.Items)
                {
                    if (item is not ObjectValueNode child)
                    {
                        before.Add(item);
                        continue;
                    }

                    var (db, post) = Split(type, child);
                    if (db != null) before.Add(db);
                    if (post != null) after.Add(post);
                }

                // 拆开 or 会提前排除仅由后置分支命中的记录.
                if (name == "or" && after.Count != 0)
                {
                    inMemory.Add(field);
                }
                else if (after.Count == 0)
                {
                    database.Add(field);
                }
                else
                {
                    if (before.Count != 0) database.Add(field.WithValue(new ListValueNode(before)));
                    inMemory.Add(field.WithValue(new ListValueNode(after)));
                }
            }
            else if (type.Fields[name].ContextData.TryGetValue(GeexFilterFieldExtensions.PostFilterProperty, out var property)
                     && property is PropertyInfo member)
            {
                _properties.Add(member);
                inMemory.Add(field);
            }
            else
            {
                database.Add(field);
            }
        }

        return (database.Count == 0 ? null : new ObjectValueNode(database),
            inMemory.Count == 0 ? null : new ObjectValueNode(inMemory));
    }
}
