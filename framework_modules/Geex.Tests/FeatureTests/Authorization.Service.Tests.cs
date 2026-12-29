using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using MongoDB.Bson;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class AuthorizationServiceTests : TestsBase
{
    public AuthorizationServiceTests(TestApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task MembershipChangesAreLocalUntilCommitAndDiscardedOnRollback()
    {
        using var scope = ScopedService.CreateScope();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var code = "member_" + ObjectId.GenerateNewId();
        var role = work.Create(new CreateRoleRequest { RoleCode = code, RoleName = code }).Id;
        var user = work.Create(new CreateUserRequest { Username = code, Password = "Local-test1!" }).Id;
        await work.SaveChanges();
        using var observer = RootService.CreateScope();
        var other = observer.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        work.GetEnforcer().ShouldBeSameAs(enforcer);
        enforcer.ShouldNotBeSameAs(other);
        scope.ServiceProvider.GetRequiredService<CasbinPolicyCache>()
            .ShouldBeSameAs(observer.ServiceProvider.GetRequiredService<CasbinPolicyCache>());

        enforcer.SetRoles(user, [role]);
        enforcer.GetRolesForUser(user).ShouldBe([role]);
        enforcer.GetUsersForRole(role).ShouldContain(user);
        enforcer.GetEnabledRolesForUser(user).ShouldBeEmpty();
        other.GetUsersForRole(role).ShouldBeEmpty();
        await work.SaveChanges();
        other.GetEnabledRolesForUser(user).ShouldBe([role]);
        enforcer.GetUsersForRole(role).ShouldContain(user);

        await using (work.StartExplicitTransaction())
        {
            enforcer.SetRoles(user, []);
            await work.SaveChanges();
            enforcer.GetRolesForUser(user).ShouldBeEmpty();
            enforcer.GetUsersForRole(role).ShouldBeEmpty();
            enforcer.GetEnabledRolesForUser(user).ShouldBe([role]);
            other.GetUsersForRole(role).ShouldContain(user);
        }
        enforcer.GetRolesForUser(user).ShouldBe([role]);
        other.GetUsersForRole(role).ShouldContain(user);

        using var next = RootService.CreateScope();
        var retry = next.ServiceProvider.GetRequiredService<IUnitOfWork>();
        retry.GetEnforcer().GetRolesForUser(user).ShouldBe([role]);
        retry.GetEnforcer().SetRoles(user, []);
        await retry.SaveChanges();
        other.GetUsersForRole(role).ShouldBeEmpty();
        other.GetEnabledRolesForUser(user).ShouldBeEmpty();
    }
}
