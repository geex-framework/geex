using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Geex.Tests.FeatureTests;

public partial class AuthorizationChangesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyRole_replaces_a_wildcard_even_when_the_expanded_grants_match(bool saveTargetFirst)
    {
        var (source, _, _) = await CreateMember();
        var (target, _, code) = await CreateMember();
        using var session = RootService.CreateScope();
        using var actor = session.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var work = session.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var enforcer = work.GetEnforcer();
        void Set(string role, List<AppPermission> permissions) => enforcer.SetPermissions(new AuthorizeRequest
        {
            Target = role, AuthorizeTargetType = AuthorizeTargetType.Role, AllowedPermissions = permissions,
            PermissionRevision = enforcer.ReadRoleGrants(role).Revision
        });
        Set(target, [new AppPermission("identity_query_*")]);
        var concrete = enforcer.ReadRoleGrants(target).Permissions;
        Assert.Contains(QueryUsers.Value, concrete);
        Set(source, AppPermission.DynamicValues.Where(p => concrete.Contains(p.Value)).ToList());
        if (saveTargetFirst) await work.SaveChanges();
        var revision = work.Query<Role>().Single(x => x.Id == target).Revision;
        await work.Request(ReviewedCopy(work, source, target, code));
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var direct = await saved.DbContext.Collection<CasbinRule>().Find(r => r.PType == "p" && r.V0 == target).ToListAsync();
        Assert.Equal(concrete, direct.Select(r => $"{r.V1}_{r.V2}_{r.V3}").Order(StringComparer.Ordinal));
        Assert.NotEqual(revision, saved.Query<Role>().Single(x => x.Id == target).Revision);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CopyRole_revisions_follow_changes_to_direct_grants(bool sourceGranted, bool targetGranted)
    {
        var tenant = "copy_" + ObjectId.GenerateNewId();
        string sourceId, targetId;
        using (var setup = RootService.CreateScope())
        {
            var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Create(new CreateTenantRequest { Code = tenant, Name = tenant });
            await work.SaveChanges();
            using var selection = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            sourceId = AddRole("source", sourceGranted);
            targetId = AddRole("target", targetGranted);
            await work.SaveChanges();

            string AddRole(string code, bool granted) => work.Create(new CreateRoleRequest
            {
                RoleCode = code, RoleName = code,
                AllowedPermissions = granted ? new List<AppPermission> { QueryUsers } : new List<AppPermission>()
            }).Id;
        }

        (string Role, string Tenant, string[] Direct) Read()
        {
            using var read = RootService.CreateScope();
            using var selection = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            return (work.Query<Role>().Single(x => x.Id == targetId).Revision,
                work.Query<Tenant>().Single(x => x.Code == tenant).Revision,
                work.GetEnforcer().ReadRoleGrants(targetId).Permissions);
        }

        var before = Read();
        using (var copy = RootService.CreateScope())
        {
            using var selection = copy.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            using var admin = copy.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            var work = copy.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await work.Request(ReviewedCopy(work, sourceId, targetId, "target"));
            await work.SaveChanges();
        }

        var after = Read();
        await TestExtensions.WriteBusinessEvidence(nameof(CopyRole_revisions_follow_changes_to_direct_grants)
            + $"_{sourceGranted}_{targetGranted}", new
            {
                tenant, sourceId, targetId,
                before = new { before.Role, before.Tenant, before.Direct },
                after = new { after.Role, after.Tenant, after.Direct }
            });
        Assert.Equal(targetGranted ? new[] { QueryUsers.Value } : Array.Empty<string>(), before.Direct);
        Assert.Equal(sourceGranted ? new[] { QueryUsers.Value } : Array.Empty<string>(), after.Direct);
        Assert.Equal(sourceGranted != targetGranted, before.Role != after.Role);
        Assert.Equal(sourceGranted != targetGranted, before.Tenant != after.Tenant);
    }
}
