using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authorization.Core.Casbin;

namespace Geex.Extensions.Authorization.Core;

internal static class PermissionSubject
{
    internal static bool IsConcrete(string subject) => !string.IsNullOrWhiteSpace(subject) && subject.Trim() != "*";

    internal static void Require(string subject)
    {
        if (!IsConcrete(subject))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "授权对象必须是具体用户或角色.");
    }

    internal static IReadOnlyDictionary<string, string[]> Sources(
        IEnumerable<(string Subject, DirectGrant Grant)> rules, IEnumerable<AppPermission> available)
    {
        var grants = rules.ToLookup(rule => rule.Grant, rule => rule.Subject);
        var result = new Dictionary<string, string[]>();
        foreach (var permission in available)
        {
            var key = new DirectGrant(permission.Mod, permission.Obj, permission.Field);
            var subjects = grants[key].Concat(grants[key with { Field = "*" }]).Distinct().ToArray();
            if (subjects.Length != 0) result[permission.Value] = subjects;
        }
        return result;
    }
}
