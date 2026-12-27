using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core.Casbin;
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
public sealed class IdentityMembershipTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static string Code() => "rel_" + ObjectId.GenerateNewId();

    private static IUser CreateUser(IUnitOfWork work) =>
        work.Create(new CreateUserRequest { Username = Code(), Password = "Local-test-1".ToMd5() });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UntrackedRoleAssignmentsCannotChangeAccessIndependentlyOfMembership(bool tenant, bool assigned)
    {
        var code = tenant ? Code() : null;
        var permission = IdentityPermission.UserPermission.Query;
        string userId, roleId, roleRevision;
        using (var setup = RootService.CreateScope())
        {
            var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            if (code != null)
            {
                work.Create(new CreateTenantRequest { Code = code, Name = code });
                await work.SaveChanges();
            }
            using var selected = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var role = work.Create(new CreateRoleRequest
            {
                RoleCode = Code(), RoleName = "Member", AllowedPermissions = new List<AppPermission> { permission }
            });
            var user = CreateUser(work);
            if (assigned) user.AssignRoles(role.Id);
            await work.SaveChanges();
            (userId, roleId, roleRevision) = (user.Id, role.Id, role.Revision);
        }

        IRbacEnforcer observer = ActivatorUtilities.CreateInstance<RbacEnforcer>(ScopedService,
            ActivatorUtilities.CreateInstance<CasbinPolicyCache>(ScopedService));
        observer.Enforce(userId, permission).ShouldBe(assigned);
        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var edit = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var tracked = edit.Query<IUser>().Single(x => x.Id == userId);
        var copy = edit.Query<IUser>().AsNoTracking().Single(x => x.Id == userId);
        Assert.NotSame(tracked, copy);
        string[] replacement = assigned ? [] : [roleId];
        var failure = Record.Exception(() => copy.AssignRoles(replacement));
        await edit.SaveChanges();

        using var read = RootService.CreateScope();
        using var tenantScope = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = check.Query<IUser>().Single(x => x.Id == userId);
        var member = check.GetEnforcer().GetRolesForUser(userId);
        var allowed = observer.Enforce(userId, permission);
        var afterRevision = check.Query<IRole>().Single(x => x.Id == roleId).Revision;
        await TestExtensions.WriteBusinessEvidence(nameof(UntrackedRoleAssignmentsCannotChangeAccessIndependentlyOfMembership),
            new { code, userId, roleId, assigned, roleRevision, afterRevision, saved.RoleIds, member, allowed, rejected = failure?.GetType().Name });
        saved.RoleIds.Contains(roleId).ShouldBe(assigned);
        member.Contains(roleId).ShouldBe(assigned);
        allowed.ShouldBe(assigned);
        observer.GetEnabledRolesForUser(userId).Contains(roleId).ShouldBe(assigned);
        afterRevision.ShouldBe(roleRevision);
        copy.RoleIds.Contains(roleId).ShouldBe(assigned);
        Assert.IsType<InvalidOperationException>(failure);
    }

    [Fact]
    public async Task UntrackedOrganizationAssignmentCannotInvalidateTheReviewedOrganization()
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = CreateUser(seed);
        var org = seed.Attach(new Org(Code(), "Workshop"));
        await seed.SaveChanges();

        using var scope = RootService.CreateScope();
        var edit = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var tracked = edit.Query<IUser>().Single(x => x.Id == user.Id);
        var copy = edit.Query<IUser>().AsNoTracking().Single(x => x.Id == user.Id);
        Assert.NotSame(tracked, copy);
        var failure = Record.Exception(() => copy.AssignOrgs(org.Code));
        await edit.SaveChanges();

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = check.Query<IUser>().Single(x => x.Id == user.Id);
        var after = check.Query<IOrg>().Single(x => x.Id == org.Id);
        await TestExtensions.WriteBusinessEvidence(nameof(UntrackedOrganizationAssignmentCannotInvalidateTheReviewedOrganization),
            new { user.Id, saved.OrgCodes, org.Code, org.Revision, afterRevision = after.Revision, rejected = failure?.GetType().Name });
        saved.OrgCodes.ShouldBeEmpty();
        after.Revision.ShouldBe(org.Revision);
        copy.OrgCodes.ShouldBeEmpty();
        Assert.IsType<InvalidOperationException>(failure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UntrackedUserCannotRevokeSessionsOrDeleteTheAccount(bool deleteUser)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var id = CreateUser(seed).Id;
        await seed.SaveChanges();
        (await seed.Request(new EnsureLocalLoginRequest { UserId = id })).ShouldBeTrue();
        await seed.SaveChanges();
        using var client = UserClient(id);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var account = work.Query<IUser>().Single(x => x.Id == id);
        var login = work.Query<UserLogin>().Single(x => x.UserId == id).Id;
        var session = work.Query<UserSession>().Single(x => x.UserId == id).Id;
        var copy = work.Query<IUser>().AsNoTracking().Single(x => x.Id == id);
        Assert.NotSame(account, copy);
        var failure = await Record.ExceptionAsync(() => deleteUser ? copy.DeleteAsync() : copy.RevokeSessionsAsync());
        var saveFailure = await Record.ExceptionAsync(async () => { await work.SaveChanges(); });

        using (var read = RootService.CreateScope())
        {
            var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var saved = check.Query<IUser>().SingleOrDefault(x => x.Id == id);
            var hasLogin = check.Query<UserLogin>().Any(x => x.UserId == id && x.Id == login);
            var hasSession = check.Query<UserSession>().Any(x => x.UserId == id && x.Id == session);
            await TestExtensions.WriteBusinessEvidence(nameof(UntrackedUserCannotRevokeSessionsOrDeleteTheAccount),
                new { id, deleteUser, hasLogin, hasSession, revision = saved?.Revision, rejected = failure?.GetType().Name,
                    saveError = saveFailure?.GetType().Name });
            Assert.Null(saveFailure);
            saved.ShouldNotBeNull().Revision.ShouldBe(account.Revision);
            hasLogin.ShouldBeTrue();
            hasSession.ShouldBeTrue();
            copy.SessionStamp.ShouldBe(account.SessionStamp);
            Assert.IsType<InvalidOperationException>(failure);
        }
        var (me, _) = await client.PostGqlRequest("query { myPermissions }");
        me["data"]!["myPermissions"].ShouldNotBeNull();

        using var removal = RootService.CreateScope();
        var change = removal.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var tracked = change.Query<IUser>().Single(x => x.Id == id);
        if (deleteUser) await tracked.DeleteAsync();
        else await tracked.RevokeSessionsAsync();
        await change.SaveChanges();
        using var after = RootService.CreateScope();
        var final = after.ServiceProvider.GetRequiredService<IUnitOfWork>();
        final.Query<IUser>().Any(x => x.Id == id).ShouldBe(!deleteUser);
        final.Query<UserLogin>().Any(x => x.UserId == id).ShouldBe(!deleteUser);
        final.Query<UserSession>().Any(x => x.UserId == id).ShouldBeFalse();
    }
}
