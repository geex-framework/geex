using System;
using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Migrations;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.Identity.Migrations;

public sealed class _639340000000000001_default_tenant_keys : DbMigration
{
    public override long Number => 639340000000000001;

    public override async Task UpgradeAsync(IUnitOfWork uow)
    {
        var db = uow.DbContext;
        // 仅修复旧版 init_default_tenant 留下的宿主索引键. 缺键的历史记录仍由业务预检处理.
        var users = db.Collection<User>();
        var orgs = db.Collection<Org>();
        var movedUsers = Builders<User>.Filter.Eq(x => x.TenantCode, "default") &
                         Builders<User>.Filter.Eq("UsernameScope", "");
        var movedOrgs = Builders<Org>.Filter.Eq(x => x.TenantCode, "default") &
                        Builders<Org>.Filter.Eq("CodeScope", "");
        var names = await users.Find(db.Session, movedUsers).Project(x => x.Username).ToListAsync();
        var codes = await orgs.Find(db.Session, movedOrgs).Project(x => x.Code).ToListAsync();
        if (names.Count == 0 && codes.Count == 0) return;

        if (await users.Find(db.Session, Builders<User>.Filter.Eq("UsernameScope", "default") &
                Builders<User>.Filter.In(x => x.Username, names)).AnyAsync() ||
            await orgs.Find(db.Session, Builders<Org>.Filter.Eq("CodeScope", "default") &
                Builders<Org>.Filter.In(x => x.Code, codes)).AnyAsync())
            throw new InvalidOperationException("请先核对默认租户中重复的用户名或组织编码, 再重试迁移.");

        if (!db.SupportTransaction) throw new InvalidOperationException("默认租户索引键修复需要数据库事务支持.");
        if (!db.Session.IsInTransaction) db.Session.StartTransaction();
        await users.UpdateManyAsync(db.Session, movedUsers, Builders<User>.Update.Set("UsernameScope", "default"));
        await orgs.UpdateManyAsync(db.Session, movedOrgs, Builders<Org>.Update.Set("CodeScope", "default"));
    }
}
