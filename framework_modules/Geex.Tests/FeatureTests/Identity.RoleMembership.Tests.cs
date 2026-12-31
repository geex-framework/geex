using Geex.Extensions.Authorization;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Entities.Exceptions;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class IdentityRoleMembershipTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static string Code() => "member_" + ObjectId.GenerateNewId();

    private static CreateUserRequest NewUser(params string[] roles) => new()
    {
        Username = Code(), Password = "Local-test-1".ToMd5(), RoleIds = [.. roles]
    };

    public enum Assignment { Repeat, RestoreMember, RestoreEmpty, AddAnother, RejectedCreation }

    [Theory]
    [InlineData(Assignment.Repeat)]
    [InlineData(Assignment.RestoreMember)]
    [InlineData(Assignment.RestoreEmpty)]
    [InlineData(Assignment.AddAnother)]
    [InlineData(Assignment.RejectedCreation)]
    public async Task UnchangedMembersKeepTheReviewedRoleEditable(Assignment assignment)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var role = seed.Attach(new Role(Code()));
        var another = seed.Attach(new Role(Code()));
        var assigned = assignment != Assignment.RestoreEmpty;
        var account = seed.Create(assigned ? NewUser(role.Id) : NewUser());
        await seed.SaveChanges();

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var reviewed = work.Query<IRole>().Single(x => x.Id == role.Id);
        var timestamp = reviewed.ModifiedOn;
        var permissions = work.GetEnforcer().ReadRoleGrants(role.Id).Revision;
        var user = work.Query<IUser>().Single(x => x.Id == account.Id);
        switch (assignment)
        {
            case Assignment.Repeat:
                user.AssignRoles(role.Id, role.Id);
                break;
            case Assignment.RestoreMember:
                user.AssignRoles([]);
                work.PreSaveChanges += () =>
                {
                    user.AssignRoles(role.Id);
                    return Task.CompletedTask;
                };
                break;
            case Assignment.RestoreEmpty:
                user.AssignRoles(role.Id);
                user.AssignRoles([]);
                break;
            case Assignment.AddAnother:
                await work.Request(new AssignRoleRequest
                {
                    Targets = [new(user.Id, user.Revision)], Roles = [role.Id, another.Id]
                });
                break;
            case Assignment.RejectedCreation:
                var invalid = NewUser(role.Id) with
                {
                    Organizations = [new(ObjectId.GenerateNewId().ToString(), Code())]
                };
                Should.Throw<BusinessException>(() => work.Create(invalid));
                break;
        }
        await work.SaveChanges();

        using var edit = RootService.CreateScope();
        var editor = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var current = editor.Query<IRole>().Single(x => x.Id == role.Id);
        var grants = editor.GetEnforcer().ReadRoleGrants(role.Id).Revision;
        var failure = Record.Exception(() => current.UpdateRole(new UpdateRoleRequest
        {
            Id = role.Id, Revision = role.Revision, Name = "Edited", PermissionRevision = permissions,
            AllowedPermissions = new List<AppPermission> { IdentityPermission.UserPermission.Query }
        }));
        await TestExtensions.WriteBusinessEvidence(nameof(UnchangedMembersKeepTheReviewedRoleEditable),
            new { assignment = assignment.ToString(), role.Id, original = role.Revision, current.Revision, timestamp,
                current.ModifiedOn, permissions, grants, error = failure?.GetType().Name });
        failure.ShouldBeNull();
        current.Revision.ShouldBe(role.Revision);
        current.ModifiedOn.ShouldBe(timestamp);
        grants.ShouldBe(permissions);
        editor.GetEnforcer().GetUsersForRole(role.Id).Contains(account.Id).ShouldBe(assigned);
        if (assignment == Assignment.AddAnother)
        {
            editor.Query<IRole>().Single(x => x.Id == another.Id).Revision.ShouldNotBe(another.Revision);
            editor.GetEnforcer().GetUsersForRole(another.Id).ShouldContain(account.Id);
        }
        await editor.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().Single(x => x.Id == role.Id);
        saved.Name.ShouldBe("Edited");
        saved.Permissions.ShouldContain(IdentityPermission.UserPermission.Query.Value);
    }

    public enum Member { New, Existing, ExistingPolicy }

    [Theory]
    [InlineData(Member.New, true)]
    [InlineData(Member.New, false)]
    [InlineData(Member.Existing, false)]
    [InlineData(Member.ExistingPolicy, false)]
    public async Task AddingAMemberChecksTheSelectedRoleThroughCommit(Member member, bool delete)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var role = seed.Attach(new Role(Code()));
        var account = member == Member.New ? null : seed.Create(NewUser());
        await seed.SaveChanges();
        if (member == Member.ExistingPolicy)
        {
            seed.GetEnforcer().SetRoles(account!.Id, [role.Id]);
            await seed.SaveChanges();
        }

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = account == null ? work.Create(NewUser(role.Id)) : work.Query<IUser>().Single(x => x.Id == account.Id);
        if (account != null) user.AssignRoles(role.Id);
        work.GetEnforcer().GetUsersForRole(role.Id).ShouldContain(user.Id);
        if (delete) await role.DeleteAsync();
        else role.UpdateRole(new UpdateRoleRequest { Id = role.Id, Revision = role.Revision, Name = "Changed" });
        await seed.SaveChanges();
        var failure = await Should.ThrowAsync<RevisionConflictException>(() => work.SaveChanges());
        failure.EntityId.ShouldBe(role.Id);

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var persisted = check.Query<IUser>().SingleOrDefault(x => x.Id == user.Id);
        var links = check.GetEnforcer().GetRolesForUser(user.Id);
        await TestExtensions.WriteBusinessEvidence(nameof(AddingAMemberChecksTheSelectedRoleThroughCommit),
            new { member = member.ToString(), delete, role.Id, failure.EntityId, roles = persisted?.RoleIds, links });
        if (member == Member.New) persisted.ShouldBeNull();
        else persisted.ShouldNotBeNull().RoleIds.ShouldBeEmpty();
        if (member == Member.ExistingPolicy) links.ShouldBe([role.Id]);
        else links.ShouldBeEmpty();
        var winner = check.Query<IRole>().SingleOrDefault(x => x.Id == role.Id);
        if (delete) winner.ShouldBeNull();
        else winner.ShouldNotBeNull().Name.ShouldBe("Changed");
    }

    public enum SelectionChange { Detach, Reload, ReloadChanged, MoveTenant }

    [Theory]
    [InlineData(SelectionChange.Detach)]
    [InlineData(SelectionChange.Reload)]
    [InlineData(SelectionChange.ReloadChanged)]
    [InlineData(SelectionChange.MoveTenant)]
    public async Task MembershipRequiresTheRoleValidatedDuringAssignment(SelectionChange change)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var role = seed.Attach(new Role(Code()));
        var user = seed.Create(NewUser());
        await seed.SaveChanges();

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var member = work.Query<IUser>().Single(x => x.Id == user.Id);
        member.AssignRoles(role.Id);
        var selected = work.Query<Role>().Single(x => x.Id == role.Id);
        if (change == SelectionChange.MoveTenant) selected.TenantCode = Code();
        else work.DbContext.Detach(selected);
        if (change == SelectionChange.ReloadChanged)
        {
            role.UpdateRole(new UpdateRoleRequest { Id = role.Id, Revision = role.Revision, Name = "Changed" });
            await seed.SaveChanges();
        }
        if (change is SelectionChange.Reload or SelectionChange.ReloadChanged)
            work.Query<Role>().Single(x => x.Id == role.Id).Revision.ShouldBe(role.Revision);
        var failure = await Record.ExceptionAsync(async () => { await work.SaveChanges(); });

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = check.Query<IUser>().Single(x => x.Id == user.Id);
        var links = check.GetEnforcer().GetRolesForUser(user.Id);
        await TestExtensions.WriteBusinessEvidence(nameof(MembershipRequiresTheRoleValidatedDuringAssignment),
            new { change = change.ToString(), role.Id, saved.RoleIds, links, error = failure?.GetType().Name });
        var persisted = check.Query<IRole>().Single(x => x.Id == role.Id);
        if (change == SelectionChange.Reload)
        {
            failure.ShouldBeNull();
            saved.RoleIds.ShouldBe([role.Id]);
            links.ShouldBe([role.Id]);
            persisted.Revision.ShouldNotBe(role.Revision);
        }
        else
        {
            saved.RoleIds.ShouldBeEmpty();
            links.ShouldBeEmpty();
            persisted.Revision.ShouldBe(role.Revision);
            Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(change == SelectionChange.ReloadChanged
                ? WriteConflictReason.RevisionChanged : WriteConflictReason.SelectionChanged);
        }
    }
}
