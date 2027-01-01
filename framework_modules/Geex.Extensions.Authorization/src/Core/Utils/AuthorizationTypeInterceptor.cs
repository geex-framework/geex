using System;
using System.Collections.Generic;
using System.Linq;
using HotChocolate.Configuration;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Definitions;

namespace Geex.Extensions.Authorization.Core.Utils;

public class AuthorizationTypeInterceptor : TypeInterceptor
{
    private readonly List<(ITypeCompletionContext Context, ObjectTypeDefinition Type)> _types = [];

    public override void OnAfterCompleteName(ITypeCompletionContext context, DefinitionBase definition)
    {
        if (context.Type is ObjectType && definition is ObjectTypeDefinition type)
            _types.Add((context, type));
        base.OnAfterCompleteName(context, definition);
    }

    public override void OnBeforeCompleteTypes()
    {
        // 此时扩展字段和自动删除操作已合并, HotChocolate 尚未处理授权指令.
        var permissions = AppPermission.DynamicValues.ToLookup(p => p.Obj, p => p.Field);
        foreach (var (context, type) in _types)
        {
            var name = type.RuntimeType.Name.ToCamelCase();
            if (!permissions.Contains(name)) continue;
            var required = permissions[name].ToHashSet();
            foreach (var field in type.Fields.Where(x => required.Contains(x.Name) && !x.ContextData.ContainsKey("Geex.Identity.DynamicDeletePermission")))
                ObjectFieldDescriptor.From(context.DescriptorContext, field).Authorize($"*_{name}_{field.Name}");
        }

        _types.Clear();
        base.OnBeforeCompleteTypes();
    }
}
