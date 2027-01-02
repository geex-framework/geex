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
            // 已显式声明权限策略或匿名访问的字段保持自身契约，不再叠加隐式通配策略。
            foreach (var field in type.Fields.Where(x => required.Contains(x.Name)
                && !x.ContextData.ContainsKey("Geex.Identity.DynamicDeletePermission")
                && !x.ContextData.ContainsKey("HotChocolate.Authorization.RequestPolicy")
                && !x.ContextData.ContainsKey("HotChocolate.Authorization.AllowAnonymous")
                && !HasExplicitAuthDirective(x)))
                ObjectFieldDescriptor.From(context.DescriptorContext, field).Authorize($"*_{name}_{field.Name}");
        }

        _types.Clear();
        base.OnBeforeCompleteTypes();
    }

    private static bool HasExplicitAuthDirective(ObjectFieldDefinition field) => field.Directives.Any(d =>
        d.Type switch
        {
            NameDirectiveReference named => named.Name is "authorize" or "allowAnonymous",
            SyntaxTypeReference syntax => syntax.Name is "authorize" or "allowAnonymous",
            ExtendedTypeDirectiveReference extended => extended.Type.ToString() is { } et && (et.EndsWith("AuthorizeDirective", StringComparison.Ordinal) || et.EndsWith("AllowAnonymousDirective", StringComparison.Ordinal)),
            _ => false,
        });
}
