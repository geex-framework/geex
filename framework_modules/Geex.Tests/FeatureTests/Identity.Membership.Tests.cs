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
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class IdentityMembershipTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static string Code() => "rel_" + ObjectId.GenerateNewId();

    private static IUser CreateUser(IUnitOfWork work) =>
        work.Create(new CreateUserRequest { Username = Code(), Password = "Local-test-1".ToMd5() });

    private static IRole CreateReaderRole(IUnitOfWork work) => work.Create(new CreateRoleRequest
    {
        RoleCode = Code(), RoleName = "Member", AllowedPermissions = new List<AppPermission> { IdentityPermission.UserPermission.Query }
    });

    private IRbacEnforcer IndependentObserver() => ActivatorUtilities.CreateInstance<RbacEnforcer>(ScopedService,
        ActivatorUtilities.CreateInstance<CasbinPolicyCache>(ScopedService));

    public enum ConcurrentChange { Grant, Revoke, Delete }

    [Theory]
    [InlineData(ConcurrentChange.Grant, false)]
    [InlineData(ConcurrentChange.Grant, true)]
    [InlineData(ConcurrentChange.Revoke, false)]
    [InlineData(ConcurrentChange.Revoke, true)]
    [InlineData(ConcurrentChange.Delete, false)]
    [InlineData(ConcurrentChange.Delete, true)]
    public async Task RepeatingOldRolesCannotUndoACommittedMembershipChange(ConcurrentChange change, bool restore)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var role = CreateReaderRole(seed);
        var alternate = restore ? seed.Attach(new Role(Code())) : null;
        var account = CreateUser(seed);
        var grant = change == ConcurrentChange.Grant;
        if (!grant) account.AssignRoles(role.Id);
        await seed.SaveChanges();
        var observer = IndependentObserver();
        observer.Enforce(account.Id, IdentityPermission.UserPermission.Query).ShouldBe(!grant);

        using var earlier = RootService.CreateScope();
        var stale = earlier.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var member = stale.Query<IUser>().Single(x => x.Id == account.Id);
        var original = member.RoleIds;
        var local = stale.GetEnforcer();
        if (restore)
        {
            // 另一角色不会与稍后提交的目标角色竞争版本.
            member.AssignRoles(alternate!.Id);
            local.GetUsersForRole(alternate.Id).ShouldContain(member.Id);
        }
        member.AssignRoles(original);
        local.GetRolesForUser(member.Id).ShouldBe(original);

        using var later = RootService.CreateScope();
        var writer = later.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var current = writer.Query<IUser>().Single(x => x.Id == account.Id);
        if (change == ConcurrentChange.Delete) await current.DeleteAsync();
        else if (grant) current.AssignRoles(role.Id);
        else current.AssignRoles([]);
        await writer.SaveChanges();
        observer.Enforce(account.Id, IdentityPermission.UserPermission.Query).ShouldBe(grant);
        var failure = await Record.ExceptionAsync(async () => { await stale.SaveChanges(); });

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = check.Query<IUser>().SingleOrDefault(x => x.Id == account.Id);
        var links = await check.DbContext.Collection<CasbinRule>()
            .Find(x => x.PType == "g" && x.V0 == account.Id).Project(x => x.V1).ToListAsync();
        var allowed = observer.Enforce(account.Id, IdentityPermission.UserPermission.Query);
        await TestExtensions.WriteBusinessEvidence(nameof(RepeatingOldRolesCannotUndoACommittedMembershipChange),
            new { change = change.ToString(), restore, account.Id, role = role.Id, roles = saved?.RoleIds, links,
                allowed, conflict = (failure as RevisionConflictException)?.EntityId });
        string[] expected = grant ? [role.Id] : [];
        if (change == ConcurrentChange.Delete) saved.ShouldBeNull();
        else
        {
            saved.ShouldNotBeNull().RoleIds.ShouldBe(expected);
            saved.Revision.ShouldBe(current.Revision);
        }
        links.ShouldBe(expected);
        check.GetEnforcer().GetUsersForRole(role.Id).Contains(account.Id).ShouldBe(grant);
        allowed.ShouldBe(grant);
        local.GetRolesForUser(account.Id).ShouldBe(expected);
        Assert.IsType<RevisionConflictException>(failure).EntityId.ShouldBe(account.Id);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UnchangedMembershipKeepsItsVersionAlongsideAnotherUsersGrant(bool assigned, bool restore)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var role = CreateReaderRole(seed);
        var original = CreateUser(seed);
        var added = CreateUser(seed);
        if (assigned) original.AssignRoles(role.Id);
        await seed.SaveChanges();

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var observer = IndependentObserver();
        _ = work.StartExplicitTransaction();
        var stable = work.Query<IUser>().Single(x => x.Id == original.Id);
        var storedTimestamp = stable.ModifiedOn;
        var active = work.Query<IUser>().Single(x => x.Id == added.Id);
        if (restore) stable.AssignRoles(assigned ? Array.Empty<string>() : [role.Id]);
        stable.AssignRoles(original.RoleIds);
        active.AssignRoles(role.Id);
        await work.SaveChanges();
        var grantedVersion = active.Revision;
        grantedVersion.ShouldNotBe(added.Revision);
        active.AssignRoles(role.Id);
        await work.SaveChanges();
        work.GetEnforcer().GetUsersForRole(role.Id).ShouldContain(active.Id);
        observer.Enforce(added.Id, IdentityPermission.UserPermission.Query).ShouldBeFalse();
        await work.CommitExplicitTransaction();

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = check.Query<IUser>().Single(x => x.Id == original.Id);
        await TestExtensions.WriteBusinessEvidence(nameof(UnchangedMembershipKeepsItsVersionAlongsideAnotherUsersGrant),
            new { assigned, restore, original.Id, storedTimestamp, saved.ModifiedOn, before = original.Revision, saved.Revision });
        saved.Revision.ShouldBe(original.Revision);
        saved.ModifiedOn.ShouldBe(storedTimestamp);
        saved.RoleIds.ShouldBe(original.RoleIds);
        check.Query<IUser>().Single(x => x.Id == added.Id).Revision.ShouldBe(grantedVersion);
        observer.Enforce(original.Id, IdentityPermission.UserPermission.Query).ShouldBe(assigned);
        observer.Enforce(added.Id, IdentityPermission.UserPermission.Query).ShouldBeTrue();
    }

    [Fact]
    public async Task DeletingUserAlsoRemovesLegacyPolicyMissingFromTheUserRecord()
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var role = CreateReaderRole(seed);
        var account = CreateUser(seed);
        await seed.SaveChanges();
        using (var imported = RootService.CreateScope())
        {
            var policies = imported.ServiceProvider.GetRequiredService<IUnitOfWork>();
            policies.GetEnforcer().SetRoles(account.Id, [role.Id]);
            await policies.SaveChanges();
        }

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var current = work.Query<IUser>().Single(x => x.Id == account.Id);
        current.RoleIds.ShouldBeEmpty();
        work.GetEnforcer().GetUsersForRole(role.Id).ShouldContain(account.Id);
        await current.DeleteAsync();
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        check.Query<IUser>().Any(x => x.Id == account.Id).ShouldBeFalse();
        check.GetEnforcer().GetRolesForUser(account.Id).ShouldBeEmpty();
        check.GetEnforcer().GetUsersForRole(role.Id).ShouldNotContain(account.Id);
    }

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
            var role = CreateReaderRole(work);
            var user = CreateUser(work);
            if (assigned) user.AssignRoles(role.Id);
            await work.SaveChanges();
            (userId, roleId, roleRevision) = (user.Id, role.Id, role.Revision);
        }

        var observer = IndependentObserver();
        observer.Enforce(userId, permission).ShouldBe(assigned);
        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var edit = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var tracked = edit.Query<IUser>().Single(x => x.Id == userId);
        var copy = edit.Query<IUser>().AsNoTracking().Single(x => x.Id == userId);
        Assert.NotSame(tracked, copy);
        string[] replacement = assigned ? [] : [roleId];
        var failure = await Record.ExceptionAsync(() => copy.AssignRoles(replacement));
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
        var failure = await Record.ExceptionAsync(() => copy.AssignOrgs(org.Code));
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
