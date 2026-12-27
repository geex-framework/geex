using Geex.Extensions.Authorization;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class IdentityRoleWriteTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static string Code() => "role_" + ObjectId.GenerateNewId();
    private static readonly AppPermission QueryUsers = IdentityPermission.UserPermission.Query;

    private static async Task<string> CreateTenant(IUnitOfWork work)
    {
        var code = Code();
        work.Create(new CreateTenantRequest { Code = code, Name = code });
        await work.SaveChanges();
        return code;
    }

    private static IRole CreateRole(IUnitOfWork work) => work.Create(new CreateRoleRequest
    {
        RoleCode = Code(), RoleName = "Reader", AllowedPermissions = new List<AppPermission> { QueryUsers }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UntrackedRoleCannotReplaceOrDeleteTheTenantDefault(bool delete)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var code = await CreateTenant(seed);
        using var initialTenant = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var original = CreateRole(seed);
        var replacement = seed.Attach(new Role(Code()));
        original.MakeDefault();
        await seed.SaveChanges();
        var selected = seed.Query<DefaultRoleSelection>().Single(x => x.TenantCode == code);
        selected.RoleId.ShouldBe(original.Id);

        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var id = delete ? original.Id : replacement.Id;
        var tracked = work.Query<IRole>().Single(x => x.Id == id);
        var copy = work.Query<IRole>().AsNoTracking().Single(x => x.Id == id);
        Assert.NotSame(tracked, copy);
        var failure = delete ? await Record.ExceptionAsync(() => copy.DeleteAsync()) : Record.Exception(copy.MakeDefault);
        var saveFailure = await Record.ExceptionAsync(async () => { await work.SaveChanges(); });

        using (var read = RootService.CreateScope())
        {
            using var tenant = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var selection = check.Query<DefaultRoleSelection>().Single(x => x.TenantCode == code);
            var defaults = check.Query<IRole>().Where(x => x.IsDefault).Select(x => x.Id).ToList();
            var saved = check.Query<IRole>().Single(x => x.Id == original.Id);
            await TestExtensions.WriteBusinessEvidence(nameof(UntrackedRoleCannotReplaceOrDeleteTheTenantDefault),
                new { delete, code, original = original.Id, replacement = replacement.Id, defaults, selection.RoleId,
                    saved.Permissions, rejected = failure?.GetType().Name, saveError = saveFailure?.GetType().Name });
            Assert.Null(saveFailure);
            defaults.ShouldBe([original.Id]);
            selection.RoleId.ShouldBe(original.Id);
            selection.Revision.ShouldBe(selected.Revision);
            saved.Revision.ShouldBe(original.Revision);
            saved.Permissions.ShouldBe([QueryUsers.Value]);
            copy.IsDefault.ShouldBe(tracked.IsDefault);
            Assert.IsType<InvalidOperationException>(failure);
        }

        if (delete) await tracked.DeleteAsync();
        else tracked.MakeDefault();
        await work.SaveChanges();
        using var after = RootService.CreateScope();
        using var finalTenant = after.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var savedWork = after.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var expected = delete ? null : replacement.Id;
        savedWork.Query<DefaultRoleSelection>().Single(x => x.TenantCode == code).RoleId.ShouldBe(expected);
        (savedWork.Query<IRole>().SingleOrDefault(x => x.IsDefault)?.Id).ShouldBe(expected);
        savedWork.Query<IRole>().Any(x => x.Id == original.Id).ShouldBe(!delete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UntrackedRoleEditCannotChangeMemberAccessWithoutUpdatingTheRole(bool tenant)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var code = tenant ? await CreateTenant(seed) : null;
        using var initialTenant = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var role = CreateRole(seed);
        var member = seed.Create(new CreateUserRequest { Username = Code(), Password = "Test-456!", RoleIds = [role.Id] });
        await seed.SaveChanges();
        seed.GetEnforcer().Enforce(member.Id, QueryUsers).ShouldBeTrue();

        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var tracked = work.Query<IRole>().Single(x => x.Id == role.Id);
        var copy = work.Query<IRole>().AsNoTracking().Single(x => x.Id == role.Id);
        Assert.NotSame(tracked, copy);
        var request = new UpdateRoleRequest
        {
            Id = role.Id, Revision = role.Revision, Name = "Visitor", AllowedPermissions = new List<AppPermission>(),
            PermissionRevision = work.GetEnforcer().ReadRoleGrants(role.Id).Revision
        };
        var failure = Record.Exception(() => copy.UpdateRole(request));
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        using var readTenant = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = check.Query<IRole>().Single(x => x.Id == role.Id);
        var allowed = check.GetEnforcer().Enforce(member.Id, QueryUsers);
        await TestExtensions.WriteBusinessEvidence(nameof(UntrackedRoleEditCannotChangeMemberAccessWithoutUpdatingTheRole),
            new { code, role.Id, saved.Name, saved.Permissions, allowed, rejected = failure?.GetType().Name });
        saved.Name.ShouldBe(role.Name);
        saved.Permissions.ShouldBe([QueryUsers.Value]);
        allowed.ShouldBeTrue();
        saved.Revision.ShouldBe(role.Revision);
        copy.Name.ShouldBe(role.Name);
        Assert.IsType<InvalidOperationException>(failure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoleEditRequiresTheReviewedIdentityEvenWhenRevisionsMatch(bool legacy)
    {
        using var setup = RootService.CreateScope();
        var seed = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var target = seed.Attach(new Role(Code()));
        var reviewed = seed.Attach(new Role(Code()));
        await seed.SaveChanges();
        var update = Builders<Role>.Update;
        await seed.DbContext.Collection<Role>().UpdateManyAsync(x => x.Id == target.Id || x.Id == reviewed.Id,
            legacy ? update.Unset(x => x.Revision) : update.Set(x => x.Revision, reviewed.Revision));

        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var role = work.Query<IRole>().Single(x => x.Id == target.Id);
        var other = work.Query<IRole>().Single(x => x.Id == reviewed.Id);
        role.Revision.ShouldBe(other.Revision);
        var failure = Record.Exception(() => role.UpdateRole(new UpdateRoleRequest
        {
            Id = other.Id, Revision = other.Revision, Name = "Misdirected"
        }));
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = check.Query<IRole>().Single(x => x.Id == target.Id);
        await TestExtensions.WriteBusinessEvidence(nameof(RoleEditRequiresTheReviewedIdentityEvenWhenRevisionsMatch),
            new { legacy, target.Id, reviewed = reviewed.Id, other.Revision, saved.Name, rejected = failure?.GetType().Name });
        saved.Name.ShouldBe(target.Name);
        saved.Revision.ShouldBe(other.Revision);
        check.Query<IRole>().Single(x => x.Id == reviewed.Id).Name.ShouldBe(reviewed.Name);
        role.Name.ShouldBe(target.Name);
        Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(WriteConflictReason.SelectionChanged);
    }
}
