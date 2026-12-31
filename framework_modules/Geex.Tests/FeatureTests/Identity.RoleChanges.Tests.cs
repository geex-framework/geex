using Geex.Extensions.Authorization;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class IdentityRoleChangeTests(TestApplicationFactory factory) : TestsBase(factory)
{
    public enum Rejection
    {
        MissingDefaultVersion, StaleDefaultVersion, StalePermissionVersion, OutsideTenantLimit
    }

    private static readonly AppPermission Users = IdentityPermission.UserPermission.Query;
    private static readonly AppPermission Roles = IdentityPermission.RolePermission.Query;

    [Theory]
    [InlineData(true, Rejection.MissingDefaultVersion)]
    [InlineData(false, Rejection.MissingDefaultVersion)]
    [InlineData(true, Rejection.StaleDefaultVersion)]
    [InlineData(false, Rejection.StaleDefaultVersion)]
    [InlineData(false, Rejection.StalePermissionVersion)]
    [InlineData(true, Rejection.OutsideTenantLimit)]
    [InlineData(false, Rejection.OutsideTenantLimit)]
    public async Task RejectedRoleChangeLeavesNothingToSaveAndCanBeCorrected(bool create, Rejection reason)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var code = "roles_" + ObjectId.GenerateNewId();
        seed.Create(new CreateTenantRequest
        {
            Code = code, Name = code, AllowedPermissions = new List<AppPermission> { Users, Roles }
        });
        await seed.SaveChanges();
        using var initial = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var oldDefault = seed.Query<DefaultRoleSelection>().Single(x => x.TenantCode == code).Revision;
        var winner = seed.Attach(new Role("winner"));
        winner.MakeDefault();
        var original = create ? null : seed.Attach(new Role("candidate", "Original"));
        await seed.SaveChanges();
        string? oldPermissions = null;
        if (original != null)
        {
            oldPermissions = seed.GetEnforcer().ReadRoleGrants(original.Id).Revision;
            original.UpdateRole(new UpdateRoleRequest
            {
                Id = original.Id, Revision = original.Revision, PermissionRevision = oldPermissions,
                AllowedPermissions = new List<AppPermission> { Users }
            });
            await seed.SaveChanges();
        }

        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var role = work.Query<IRole>().SingleOrDefault(x => x.Code == "candidate");
        var selection = work.Query<DefaultRoleSelection>().Single(x => x.TenantCode == code);
        var reviewedDefault = selection.Revision;
        var tenantRevision = work.Query<ITenant>().Single(x => x.Code == code).Revision;
        var reviewedPermissions = role == null ? null : work.GetEnforcer().ReadRoleGrants(role.Id).Revision;
        selection.RoleId.ShouldBe(winner.Id);
        reviewedDefault.ShouldNotBe(oldDefault);
        if (!create) reviewedPermissions.ShouldNotBe(oldPermissions);

        void Apply(Rejection? invalid)
        {
            var version = invalid switch
            {
                Rejection.MissingDefaultVersion => null,
                Rejection.StaleDefaultVersion => oldDefault,
                _ => reviewedDefault
            };
            var permissions = new List<AppPermission>
            {
                invalid == Rejection.OutsideTenantLimit ? IdentityPermission.RolePermission.Create : Roles
            };
            if (create)
                work.Create(new CreateRoleRequest
                {
                    RoleCode = "candidate", RoleName = "Updated", IsDefault = true, DefaultRoleRevision = version,
                    AllowedPermissions = permissions
                });
            else
                role!.UpdateRole(new UpdateRoleRequest
                {
                    Id = role.Id, Revision = original!.Revision, Name = "Updated", IsDefault = true, DefaultRoleRevision = version,
                    AllowedPermissions = permissions,
                    PermissionRevision = invalid == Rejection.StalePermissionVersion ? oldPermissions : reviewedPermissions
                });
        }

        var failure = Record.Exception(() => Apply(reason));
        await work.SaveChanges();
        using (var read = RootService.CreateScope())
        {
            using var tenant = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var saved = check.Query<IRole>().SingleOrDefault(x => x.Code == "candidate");
            var selected = check.Query<DefaultRoleSelection>().Single(x => x.TenantCode == code);
            var defaults = check.Query<IRole>().Where(x => x.IsDefault).Select(x => x.Id).ToList();
            var afterTenant = check.Query<ITenant>().Single(x => x.Code == code).Revision;
            await TestExtensions.WriteBusinessEvidence(nameof(RejectedRoleChangeLeavesNothingToSaveAndCanBeCorrected),
                new { create, reason = reason.ToString(), rejected = failure?.GetType().Name, winner = winner.Id, selected.RoleId,
                    defaults, id = saved?.Id, name = saved?.Name, permissions = saved?.Permissions, tenantRevision, afterTenant });
            if (reason == Rejection.OutsideTenantLimit)
                Assert.IsType<BusinessException>(failure);
            else
                Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(WriteConflictReason.RevisionChanged);
            if (create)
                saved.ShouldBeNull();
            else
            {
                saved.ShouldNotBeNull().Name.ShouldBe("Original");
                saved.Permissions.ShouldBe([Users.Value]);
                saved.Revision.ShouldBe(original!.Revision);
            }
            selected.RoleId.ShouldBe(winner.Id);
            selected.Revision.ShouldBe(reviewedDefault);
            defaults.ShouldBe([winner.Id]);
            afterTenant.ShouldBe(tenantRevision);
        }

        Apply(null);
        await work.SaveChanges();
        using var after = RootService.CreateScope();
        using var renewed = after.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var final = after.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var candidate = final.Query<IRole>().Single(x => x.Code == "candidate");
        candidate.Name.ShouldBe("Updated");
        candidate.Permissions.ShouldBe([Roles.Value]);
        final.Query<IRole>().Single(x => x.IsDefault).Id.ShouldBe(candidate.Id);
        final.Query<DefaultRoleSelection>().Single(x => x.TenantCode == code).RoleId.ShouldBe(candidate.Id);
    }
}
