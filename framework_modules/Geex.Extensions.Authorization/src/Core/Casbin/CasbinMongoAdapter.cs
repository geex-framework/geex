using System.Collections.Generic;
using System.Linq;
using MongoDB.Driver;
using MongoDB.Entities;
using NetCasbin.Model;
using NetCasbin.Persist;

namespace Geex.Extensions.Authorization.Core.Casbin;

internal static class CasbinMongoAdapter
{
    public static void LoadPolicy(Model model)
    {
        var rules = DB.Collection<CasbinRule>().Find(rule => rule.V0 != "*").ToList();
        foreach (var rule in rules)
        {
            if (!PermissionSubject.IsConcrete(rule.V0) ||
                rule.PType.StartsWith("g") && !PermissionSubject.IsConcrete(rule.V1)) continue;
            var fields = new[] { rule.PType, rule.V0, rule.V1, rule.V2, rule.V3, rule.V4, rule.V5 };
            model.TryLoadPolicyLine(fields.Where(x => !string.IsNullOrEmpty(x)).Select(x => x.Trim()).ToArray());
        }
    }

    public static ILookup<string, string> LoadMemberships(IReadOnlyCollection<string> users) =>
        DB.Collection<CasbinRule>().Find(rule => rule.PType == "g" && users.Contains(rule.V0))
            .Project(rule => new { rule.V0, rule.V1 }).ToList()
            .Where(rule => PermissionSubject.IsConcrete(rule.V1))
            .ToLookup(rule => rule.V0, rule => rule.V1);
}
