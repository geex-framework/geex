using System.Collections.Generic;
using System.Linq;
using MongoDB.Driver;
using MongoDB.Entities;
using NetCasbin.Model;
using NetCasbin.Persist;

namespace Geex.Extensions.Authorization.Core.Casbin;

internal readonly record struct DirectGrant(string Module, string Object, string Field);

internal static class CasbinMongoAdapter
{
    public static ILookup<string, DirectGrant> LoadPolicy(Model model)
    {
        var rules = DB.Collection<CasbinRule>().Find(rule => rule.V0 != "*").ToList();
        foreach (var rule in rules)
        {
            if (!PermissionSubject.IsConcrete(rule.V0) ||
                rule.PType.StartsWith("g") && !PermissionSubject.IsConcrete(rule.V1)) continue;
            var fields = new[] { rule.PType, rule.V0, rule.V1, rule.V2, rule.V3, rule.V4, rule.V5 };
            model.TryLoadPolicyLine(fields.Where(x => !string.IsNullOrEmpty(x)).Select(x => x.Trim()).ToArray());
        }
        return rules.Where(rule => rule.PType == "p")
            .ToLookup(rule => rule.V0, rule => new DirectGrant(rule.V1, rule.V2, rule.V3));
    }

    public static (HashSet<string> Roles, HashSet<DirectGrant> Grants) LoadSubject(string subject)
    {
        var rules = DB.Collection<CasbinRule>().Find(rule => rule.V0 == subject && (rule.PType == "g" || rule.PType == "p"))
            .Project(rule => new { rule.PType, rule.V1, rule.V2, rule.V3 }).ToList();
        var roles = rules.Where(rule => rule.PType == "g" && PermissionSubject.IsConcrete(rule.V1))
            .Select(rule => rule.V1).ToHashSet();
        var grants = rules.Where(rule => rule.PType == "p")
            .Select(rule => new DirectGrant(rule.V1, rule.V2, rule.V3)).ToHashSet();
        return (roles, grants);
    }

    public static ILookup<string, string> LoadMemberships(IReadOnlyCollection<string> users) =>
        DB.Collection<CasbinRule>().Find(rule => rule.PType == "g" && users.Contains(rule.V0))
            .Project(rule => new { rule.V0, rule.V1 }).ToList()
            .Where(rule => PermissionSubject.IsConcrete(rule.V0) && PermissionSubject.IsConcrete(rule.V1))
            .ToLookup(rule => rule.V0, rule => rule.V1);

    public static List<string> LoadMembers(string role) => !PermissionSubject.IsConcrete(role) ? [] :
        DB.Collection<CasbinRule>().Find(rule => rule.PType == "g" && rule.V1 == role)
            .Project(rule => rule.V0).ToList().Where(PermissionSubject.IsConcrete).Distinct().ToList();
}
