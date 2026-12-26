using System.Collections.Generic;
using System.Linq;

namespace Geex.Extensions.Authorization.Core;

internal static class PermissionSubject
{
    internal static bool IsConcrete(string subject) => !string.IsNullOrWhiteSpace(subject) && subject.Trim() != "*";

    internal static void Require(string subject)
    {
        if (!IsConcrete(subject))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "授权对象必须是具体用户或角色.");
    }

    // The matcher keys policies by object and field. A cached EnforceEx only returns its decision.
    internal static IReadOnlyDictionary<string, string[]> Sources(IEnumerable<(string Subject, string Object, string Field)> rules, PermissionScope? scope = null)
    {
        var grants = rules.ToLookup(rule => (rule.Object, rule.Field), rule => rule.Subject);
        return AppPermission.DynamicValues
            .Where(permission => scope == null || scope.Allows(permission.Value))
            .Select(permission => (permission.Value, Sources: grants[(permission.Obj, permission.Field)]
                .Concat(grants[(permission.Obj, "*")]).Distinct().ToArray()))
            .Where(item => item.Sources.Length != 0)
            .ToDictionary(item => item.Value, item => item.Sources);
    }
}
