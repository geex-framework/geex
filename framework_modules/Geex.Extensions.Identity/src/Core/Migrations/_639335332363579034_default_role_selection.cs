using System;
using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Migrations;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.Identity.Migrations;

public sealed class _639335332363579034_default_role_selection : DbMigration
{
    public override long Number => 639335332363579034;

    public override async Task UpgradeAsync(IUnitOfWork uow)
    {
        var db = uow.DbContext;
        var rows = await db.Collection<Role>().Find(db.Session, r => r.IsDefault)
            .Project(r => new { r.TenantCode, r.Id }).ToListAsync();
        var groups = rows.GroupBy(r => r.TenantCode ?? "").ToArray();
        var conflicts = groups.Where(g => g.Count() > 1)
            .Select(g => $"[{g.Key}] {string.Join(", ", g.Select(r => r.Id))}").ToArray();
        if (conflicts.Length > 0)
            throw new InvalidOperationException("请先核对以下租户的多个默认角色. " + string.Join(" / ", conflicts));

        var selections = uow.Query<DefaultRoleSelection>().ToDictionary(s => s.TenantCode);
        foreach (var group in groups)
        {
            var id = group.Single().Id;
            if (!selections.TryGetValue(group.Key, out var current))
                uow.Attach(new DefaultRoleSelection(group.Key, id));
            else if (current.RoleId != id)
                throw new InvalidOperationException($"租户 [{group.Key}] 的默认角色与现有引用不一致, 请先核对.");
        }
    }
}
