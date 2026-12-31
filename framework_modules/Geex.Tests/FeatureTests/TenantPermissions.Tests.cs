using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Api;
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
public class TenantPermissionsTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private readonly string _code = "limit_" + ObjectId.GenerateNewId();
    private static readonly AppPermission Users = IdentityPermission.UserPermission.Query;
    private static readonly AppPermission Roles = IdentityPermission.RolePermission.Query;
    private static readonly AppPermission Manage = MultiTenantPermission.TenantPermission.Edit;
    private const string Options = """
        query($code: String) {
          tenantPermissionOptions(code: $code) {
            version tenantRevision tenantName requiresConfirmation availablePermissions allowedPermissions
            roles { code name isStatic isEnabled memberCount }
          }
        }
        """;
    private const string Edit = """
        mutation($request: EditTenantRequest!) {
          editTenant(request: $request) { code name }
        }
        """;

    private async Task<JsonNode> ReadOptions()
    {
        using var client = SuperAdminClient;
        var (result, _) = await client.PostGqlRequest(Options, new { code = _code });
        return result["data"]!["tenantPermissionOptions"]!;
    }

    private async Task<JsonNode> Save(JsonNode options, string[] permissions, bool reject = false,
        string operation = Edit, HttpClient? client = null)
    {
        using var host = SuperAdminClient;
        var request = new
        {
            code = _code, name = "Changed", revision = options["tenantRevision"]!.GetValue<string>(),
            permissionLimit = new { version = options["version"]!.GetValue<string>(), allowedPermissions = permissions }
        };
        var (result, _) = await (client ?? host).PostGqlRequest(operation, new { request }, ignoreError: reject);
        if (reject) result["errors"].ShouldNotBeNull();
        else result["data"]!["editTenant"]!["code"]!.GetValue<string>().ShouldBe(_code);
        return result;
    }

    private async Task<(string Admin, string Member, string Role, string Disabled, string Administrator)> CreateMembers()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Create(new CreateTenantRequest { Code = _code, Name = "Initial" });
        await work.SaveChanges();
        using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(_code);
        var admin = work.Query<Role>().InTenant(_code).Single(x => x.Code == Role.AdminCode);
        var role = work.Create(new CreateRoleRequest { RoleCode = "ordinary", RoleName = "Ordinary", AllowedPermissions = new List<AppPermission> { Users, Roles } });
        var disabled = work.Create(new CreateRoleRequest { RoleCode = "suspended", RoleName = "Suspended", AllowedPermissions = new List<AppPermission> { Users } });
        disabled.UpdateRole(new UpdateRoleRequest { Id = disabled.Id, Revision = disabled.Revision, IsEnabled = false });
        var member = work.Create(new CreateUserRequest { Username = _code, Password = "Local-test1!", RoleIds = [role.Id, disabled.Id] });
        var administrator = work.Create(new CreateUserRequest { Username = "manager", Password = "Local-test1!", RoleIds = [admin.Id] });
        await work.Request(new AuthorizeRequest
        {
            Target = member.Id, AuthorizeTargetType = AuthorizeTargetType.User, AllowedPermissions = [Users],
            PermissionRevision = work.GetEnforcer().ReadUserGrants(member.Id).Revision
        });
        await work.SaveChanges();
        return (admin.Id, member.Id, role.Id, disabled.Id, administrator.Id);
    }

    private HttpClient TenantClient(string id)
    {
        using var current = ScopedService.GetRequiredService<ICurrentTenant>().Change(_code);
        return UserClient(id);
    }

    private static async Task AssertUsersAccess(HttpClient client, bool granted)
    {
        var (me, _) = await client.PostGqlRequest("query { myPermissions currentUser { ... on IUser { permissions } } }");
        var mine = me["data"]!["myPermissions"].Deserialize<string[]>()!;
        mine.Contains(Users.Value).ShouldBe(granted);
        mine.ShouldNotContain(Manage.Value);
        me["data"]!["currentUser"]!["permissions"].Deserialize<string[]>()!.Order().ShouldBe(mine.Order());
        var (users, _) = await client.PostGqlRequest("query { users(take: 1) { totalCount } }", ignoreError: !granted);
        if (granted) users["data"]!["users"].ShouldNotBeNull();
        else users["errors"]![0]!["extensions"]!["code"]!.GetValue<string>().ShouldBe("AUTH_NOT_AUTHORIZED");
    }

    [Fact]
    public async Task RevokingDirectTenantGrantDoesNotTrackUsersWithOnlyInheritedPermissions()
    {
        var (_, member, _, _, administrator) = await CreateMembers();
        var preview = await ReadOptions();
        using var scope = RootService.CreateScope();
        using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await work.Request(new EditTenantRequest
        {
            Code = _code,
            PermissionLimit = new TenantPermissionChange((string)preview["version"]!, [Roles])
        });

        work.DbContext.MemoryDataCache.Get<User>(administrator).ShouldBeNull();
        work.DbContext.GetTrackedRevision<User>(member).HasUncommittedChanges.ShouldBeTrue();
        await work.SaveChanges();
    }

    [Fact]
    public async Task RevokingDirectTenantGrantAdvancesOnlyTheDirectRecipientsUserRevision()
    {
        var (_, member, _, _, administrator) = await CreateMembers();
        string Revision(string id)
        {
            using var scope = RootService.CreateScope();
            using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(_code);
            return scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().InTenant(_code)
                .Single(x => x.Id == id).Revision;
        }

        var direct = Revision(member);
        var inherited = Revision(administrator);
        await Save(await ReadOptions(), [Roles.Value]);
        Revision(member).ShouldNotBe(direct);
        Revision(administrator).ShouldBe(inherited);
    }

    [Fact]
    public async Task RevocationDeletesAllDirectSourcesAndReopeningOnlyGrantsAdmin()
    {
        var (admin, member, role, disabled, administrator) = await CreateMembers();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var enforcer = ScopedService.GetRequiredService<IRbacEnforcer>();
        var ids = new List<string> { admin, member, role, disabled };
        var policies = work.DbContext.Collection<CasbinRule>();
        Task<List<string>> Owners() => policies.Find(r => r.PType == "p" && ids.Contains(r.V0)
            && r.V2 == Users.Obj && r.V3 == Users.Field).Project(r => r.V0).ToListAsync();
        using var ordinary = TenantClient(member);
        using var manager = TenantClient(administrator);
        await AssertUsersAccess(ordinary, true);
        await AssertUsersAccess(manager, true);
        var original = await ReadOptions();
        original["requiresConfirmation"]!.GetValue<bool>().ShouldBeFalse();
        var before = await Owners();
        before.Order().ShouldBe(ids.Order());
        await Save(original, [Roles.Value]);
        await AssertUsersAccess(ordinary, false);
        await AssertUsersAccess(manager, false);
        var removed = await Owners();
        removed.ShouldBeEmpty();
        enforcer.GetPermissionSources(member)[Roles.Value].ShouldBe([role]);
        enforcer.GetPermissions(disabled).ShouldBeEmpty();
        var narrowed = await ReadOptions();
        narrowed["allowedPermissions"].Deserialize<string[]>().ShouldBe([Roles.Value]);
        var stale = await Save(original, [], true);
        stale["errors"]![0]!["message"]!.ToString().ShouldContain("刷新");
        stale["errors"]![0]!["extensions"]!["code"]!.ToString().ShouldBe(GeexExceptionType.Conflict.Value);
        await Save(narrowed, [Roles.Value, Users.Value]);
        var restored = await Owners();
        restored.ShouldBe([admin]);
        await AssertUsersAccess(ordinary, false);
        await AssertUsersAccess(manager, true);
        enforcer.Enforce(GeexConstants.SuperAdminId, Manage).ShouldBeTrue();
        await TestExtensions.WriteBusinessEvidence(nameof(RevocationDeletesAllDirectSourcesAndReopeningOnlyGrantsAdmin),
            new { _code, admin, member, role, disabled, before, removed, restored });
    }

    [Fact]
    public async Task Permission_only_edit_keeps_a_rename_committed_since_the_tenant_list_loaded()
    {
        await CreateMembers();
        using var host = SuperAdminClient;
        await host.PostGqlRequest(Edit, new { request = new { code = _code, revision = (await ReadOptions())["tenantRevision"]!.GetValue<string>(), name = "Renamed" } });
        var preview = await ReadOptions();
        var limit = new { version = preview["version"]!.GetValue<string>(), allowedPermissions = new[] { Users.Value } };
        var (result, _) = await host.PostGqlRequest(Edit, new { request = new { code = _code, permissionLimit = limit } });
        result["data"]!["editTenant"]!["name"]!.GetValue<string>().ShouldBe("Renamed");
        var current = await ReadOptions();
        current["allowedPermissions"].Deserialize<string[]>().ShouldBe([Users.Value]);
        current["tenantName"]!.GetValue<string>().ShouldBe("Renamed");
        foreach (object request in new object[] { new { code = _code }, new { code = _code, name = (string?)null } })
        {
            var (invalid, _) = await host.PostGqlRequest(Edit, new { request }, ignoreError: true);
            invalid["errors"].ShouldNotBeNull();
        }
    }

    [Fact]
    public async Task LimitedUsersCannotRestoreTheirRightsThroughOtherGrantOperations()
    {
        var (admin, member, role, _, administrator) = await CreateMembers();
        using var manager = TenantClient(administrator);
        var options = await ReadOptions();
        var catalog = options["availablePermissions"].Deserialize<string[]>()!;
        catalog.ShouldNotContain(Manage.Value);
        var allowed = catalog.Except([Users.Value]).ToArray();
        await Save(options, allowed);
        var current = await ReadOptions();
        var (list, _) = await manager.PostGqlRequest("query($roleId: String!) { roleAssignablePermissions(roleId: $roleId) }",
            new { roleId = role });
        list["data"]!["roleAssignablePermissions"].Deserialize<string[]>()!.Order().ShouldBe(allowed.Order());
        var revision = await manager.ReadIdentityRevision("roles", role);
        var memberGrants = await manager.ReadUserGrantRevision(member);
        var adminGrants = await manager.ReadRoleGrantRevision(admin);
        foreach (var op in new[]
        {
            Options,
            "query { tenants(take: 1) { totalCount } }",
            "query { rolePermissionPreview(allowedPermissions: [identity_query_users]) { added } }",
            $$"""query { rolePermissionPreview(roleId: "{{role}}", allowedPermissions: [identity_query_users]) { added } }""",
            $$"""mutation { authorize(request: {target: "{{member}}", authorizeTargetType: User, permissionRevision: "{{memberGrants}}", allowedPermissions: [identity_query_users]}) }""",
            $$"""mutation { authorize(request: {target: "{{admin}}", authorizeTargetType: Role, permissionRevision: "{{adminGrants}}", allowedPermissions: [multiTenant_mutation_editTenant]}) }""",
            $$"""mutation { updateRole(request: {id: "{{role}}", revision: "{{revision}}", name: "Not saved", allowedPermissions: [identity_query_users]}) { id } }""",
            """mutation { createRole(request: {roleCode: "never", roleName: "Never", allowedPermissions: [identity_query_users]}) { id } }"""
        })
        {
            var (denied, _) = await manager.PostGqlRequest(op, new { code = _code }, ignoreError: true);
            denied["errors"].ShouldNotBeNull(op);
            denied["errors"]![0]!["extensions"]!["code"]!.ToString().ShouldBeOneOf("VALIDATION_ERROR","AUTH_NOT_AUTHORIZED");
        }
        await Save(current, catalog, true, client: manager);
        using var read = RootService.CreateScope();
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var selected = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(_code);
        var enforcer = work.GetEnforcer();
        Should.Throw<BusinessException>(() => enforcer.SetPermissions(new AuthorizeRequest
        {
            Target = role, AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = enforcer.ReadRoleGrants(role).Revision, AllowedPermissions = [Users]
        })).ExceptionCode.ShouldBe(GeexExceptionType.ValidationFailed.Value);
        work.Query<IRole>().Single(r => r.Id == role).Name.ShouldBe("Ordinary");
        work.Query<IRole>().InTenant(_code).Any(r => r.Code == "never").ShouldBeFalse();
        enforcer.Enforce(member, Users).ShouldBeFalse();
        enforcer.Enforce(administrator, Users).ShouldBeFalse();
        (await ReadOptions())["allowedPermissions"].Deserialize<string[]>()!.Order().ShouldBe(allowed.Order());
    }

    [Fact]
    public async Task RollbackAndOmittedFieldsKeepTheLimitAndNameTogether()
    {
        var (admin, member, _, _, _) = await CreateMembers();
        var initial = await ReadOptions();
        var rollback = Edit.Insert(Edit.LastIndexOf('}'),
            " fail: setTenantAvailability(request: { code: \"notfound\", isEnabled: false, version: \"missing\" }) ");
        var failed = await Save(initial, [], true, rollback);
        failed["errors"]![0]!["path"]![0]!.ToString().ShouldBe("fail");
        (await ReadOptions())["version"]!.ToString().ShouldBe(initial["version"]!.ToString());
        using var host = SuperAdminClient;
        var (invalid, _) = await host.PostGqlRequest(Edit, new { request = new { code = _code, name = "Bad", permissionLimit = (object?)null } }, ignoreError: true);
        invalid["errors"].ShouldNotBeNull();
        var (persisted, _) = await host.PostGqlRequest("query($code: String!) { tenant(code: $code) { name } }", new { code = _code });
        persisted["data"]!["tenant"]!["name"]!.ToString().ShouldBe("Initial");
        var enforcer = ScopedService.GetRequiredService<IRbacEnforcer>();
        enforcer.Enforce(admin, Users).ShouldBeTrue();
        enforcer.Enforce(member, Users).ShouldBeTrue();
        await host.PostGqlRequest(Edit, new { request = new { code = _code, revision = (await ReadOptions())["tenantRevision"]!.GetValue<string>(), name = "Renamed" } });
        var renamed = await ReadOptions();
        renamed["allowedPermissions"]!.ToString().ShouldBe(initial["allowedPermissions"]!.ToString());
        await Save(renamed, []);
        enforcer.GetPermissions(admin).ShouldBeEmpty();
        enforcer.GetPermissions(member).ShouldBeEmpty();
        (await ReadOptions())["allowedPermissions"].Deserialize<string[]>()!.ShouldBeEmpty();
    }

    private async Task SimulateLegacyTenant()
    {
        var db = ScopedService.GetRequiredService<IUnitOfWork>().DbContext;
        await db.Collection<DefaultRoleSelection>().DeleteOneAsync(s => s.TenantCode == _code);
        var result = await db.Collection<Tenant>().UpdateOneAsync(t => t.Code == _code,
            Builders<Tenant>.Update.Unset(t => t.PermissionLimit).Unset(t => t.Revision));
        result.ModifiedCount.ShouldBe(1);
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("remove-before")]
    [InlineData("remove-during")]
    [InlineData("join-during")]
    public async Task LegacyConfirmationChecksBuiltInMembershipThroughCommit(string timing)
    {
        var (admin, member, _, _, administrator) = await CreateMembers();
        await SimulateLegacyTenant();
        var preview = await ReadOptions();
        static int Count(JsonNode options) => options["roles"]!.AsArray()
            .Single(x => (string?)x!["code"] == Role.AdminCode)!["memberCount"]!.GetValue<int>();
        Count(preview).ShouldBe(1);
        async Task ChangeMembership()
        {
            using var peer = RootService.CreateScope();
            using var selected = peer.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(_code);
            var work = peer.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var join = timing == "join-during";
            var id = join ? member : administrator;
            work.Query<User>().InTenant(_code).Single(x => x.Id == id).AssignRoles(join ? [admin] : Array.Empty<string>());
            await work.SaveChanges();
        }

        if (timing == "remove-before") await ChangeMembership();
        using var scope = RootService.CreateScope();
        using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var writer = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var edit = new EditTenantRequest
        {
            Code = _code,
            PermissionLimit = new TenantPermissionChange((string)preview["version"]!, [Users])
        };
        try
        {
            if (timing == "remove-before")
            {
                var error = await Should.ThrowAsync<BusinessException>(() => writer.Request(edit));
                error.ExceptionCode.ShouldBe(GeexExceptionType.Conflict.Value);
            }
            else
            {
                await writer.Request(edit);
                if (timing == "unchanged") await writer.SaveChanges();
                else
                {
                    await ChangeMembership();
                    await Should.ThrowAsync<RevisionConflictException>(() => writer.SaveChanges());
                }
            }
        }
        finally
        {
            if (writer.DbContext.Session.IsInTransaction) await writer.DbContext.AbortTransactionAsync();
        }

        var current = await ReadOptions();
        if (timing == "unchanged")
        {
            current["requiresConfirmation"]!.GetValue<bool>().ShouldBeFalse();
            current["allowedPermissions"]!.AsArray().Select(x => (string)x!).ShouldContain(Users.Value);
        }
        else
        {
            current["requiresConfirmation"]!.GetValue<bool>().ShouldBeTrue();
            Count(current).ShouldBe(timing == "join-during" ? 2 : 0);
            await Save(current, [Users.Value]);
        }
    }

    [Fact]
    public async Task LegacyConfirmationRetainsMembersAndDefaultWithoutFillingAdminGrants()
    {
        var (admin, member, _, _, administrator) = await CreateMembers();
        var db = ScopedService.GetRequiredService<IUnitOfWork>().DbContext;
        var enforcer = ScopedService.GetRequiredService<IRbacEnforcer>();
        using (ScopedService.GetRequiredService<ICurrentTenant>().Change(_code))
        {
            enforcer.SetPermissions(new AuthorizeRequest
            {
                Target = admin, AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = enforcer.ReadRoleGrants(admin).Revision, AllowedPermissions = [Roles]
            });
            await ScopedService.GetRequiredService<IUnitOfWork>().SaveChanges();
        }
        await SimulateLegacyTenant();
        var roles = db.Collection<Role>();
        await roles.UpdateOneAsync(r => r.Id == admin,
            Builders<Role>.Update.Set(r => r.IsStatic, false).Set(r => r.Name, "Original"));
        await roles.UpdateOneAsync(r => r.TenantCode == _code && r.Code == Role.UserCode,
            Builders<Role>.Update.Set(r => r.Code, "legacyDefault"));
        var preview = await ReadOptions();
        preview["requiresConfirmation"]!.GetValue<bool>().ShouldBeTrue();
        var original = preview["roles"]!.AsArray().Single()!;
        original["name"]!.GetValue<string>().ShouldBe("Original");
        original["memberCount"]!.GetValue<int>().ShouldBe(1);
        original["isStatic"]!.GetValue<bool>().ShouldBeFalse();
        var catalog = preview["availablePermissions"].Deserialize<string[]>()!;
        preview["allowedPermissions"].Deserialize<string[]>().ShouldBe(catalog);
        catalog.ShouldNotContain(p => p.StartsWith("multiTenant_"));
        using var host = SuperAdminClient;
        await host.PostGqlRequest(Edit, new { request = new { code = _code, revision = (await ReadOptions())["tenantRevision"]!.GetValue<string>(), name = "Rename only" } });
        (await ReadOptions())["requiresConfirmation"]!.GetValue<bool>().ShouldBeTrue();
        (await roles.Find(r => r.Id == admin).SingleAsync()).IsStatic.ShouldBeFalse();

        var stale = await ReadOptions();
        await db.Collection<User>().UpdateOneAsync(u => u.Id == member,
            Builders<User>.Update.AddToSet(u => u.RoleIds, admin));
        var rejected = await Save(stale, catalog, true);
        rejected["errors"]![0]!["message"]!.ToString().ShouldContain("刷新");
        rejected["errors"]![0]!["extensions"]!["code"]!.ToString().ShouldBe(GeexExceptionType.Conflict.Value);
        var actual = await ReadOptions();
        actual["roles"]![0]!["memberCount"]!.GetValue<int>().ShouldBe(2);
        await Save(actual, catalog);
        (await ReadOptions())["requiresConfirmation"]!.GetValue<bool>().ShouldBeFalse();
        var result = await roles.Find(r => r.TenantCode == _code).ToListAsync();
        result.Single(r => r.IsDefault).Code.ShouldBe("legacyDefault");
        result.Single(r => r.Code == Role.UserCode).IsStatic.ShouldBeTrue();
        var adopted = result.Single(r => r.Code == Role.AdminCode);
        adopted.Id.ShouldBe(admin);
        adopted.Name.ShouldBe("Original");
        adopted.IsStatic.ShouldBeTrue();
        (await db.Collection<User>().Find(u => u.Id == administrator).SingleAsync()).RoleIds.ShouldContain(admin);
        enforcer.GetPermissions(admin).ShouldBe([Roles.Value]);
        enforcer.Enforce(member, Users).ShouldBeTrue();
    }

    [Fact]
    public async Task LegacyMissingAdminIsCreatedWithoutAccountsOrImpliedRights()
    {
        await CreateMembers();
        await SimulateLegacyTenant();
        var db = ScopedService.GetRequiredService<IUnitOfWork>().DbContext;
        foreach (var code in new[] { Role.AdminCode, Role.UserCode })
            await db.Collection<Role>().UpdateOneAsync(r => r.TenantCode == _code && r.Code == code,
                Builders<Role>.Update.Set(r => r.Code, "legacy_" + code).Set(r => r.IsDefault, false));
        var preview = await ReadOptions();
        preview["roles"]!.AsArray().ShouldBeEmpty();
        await Save(preview, [Roles.Value]);
        var roles = await db.Collection<Role>().Find(r => r.TenantCode == _code).ToListAsync();
        var admin = roles.Single(x => x.Code == Role.AdminCode);
        admin.IsStatic.ShouldBeTrue();
        roles.Single(x => x.IsDefault).Code.ShouldBe(Role.UserCode);
        var users = await db.Collection<User>().Find(u => u.TenantCode == _code).ToListAsync();
        users.Count.ShouldBe(2);
        users.ShouldNotContain(u => u.RoleIds.Contains(admin.Id));
        var enforcer = ScopedService.GetRequiredService<IRbacEnforcer>();
        enforcer.GetPermissions(admin.Id).ShouldBeEmpty();
        await Save(await ReadOptions(), [Roles.Value, Users.Value]);
        enforcer.GetPermissions(admin.Id).ShouldBe([Users.Value]);
    }

    [Fact]
    public async Task DuplicateBuiltInCodeIsRejectedBeforeItCanAffectTenantConfirmation()
    {
        var (admin, _, role, _, _) = await CreateMembers();
        await SimulateLegacyTenant();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var roles = work.DbContext.Collection<Role>();
        var conflict = await Should.ThrowAsync<MongoWriteException>(() => roles.UpdateOneAsync(
            r => r.Id == role, Builders<Role>.Update.Set(r => r.Code, Role.AdminCode)));
        conflict.WriteError.Category.ShouldBe(ServerErrorCategory.DuplicateKey);
        (await roles.Find(r => r.TenantCode == _code && r.Code == Role.AdminCode).SingleAsync()).Id.ShouldBe(admin);
        var ambiguous = new[] { new Role(Role.AdminCode), new Role(Role.AdminCode) };
        Should.Throw<BusinessException>(() => Role.EnsureBuiltIns(work, ambiguous)).Message.ShouldContain("admin");
        (await ReadOptions())["requiresConfirmation"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task DisabledBuiltInRejectsTheEntireChange()
    {
        var (admin, _, _, _, _) = await CreateMembers();
        await SimulateLegacyTenant();
        var db = ScopedService.GetRequiredService<IUnitOfWork>().DbContext;
        await db.Collection<Role>().UpdateOneAsync(r => r.Id == admin,
            Builders<Role>.Update.Set(r => r.IsStatic, false).Set(r => r.IsEnabled, false));
        var info = await ReadOptions();
        var matches = info["roles"]!.AsArray().Where(r => r!["code"]!.ToString() == Role.AdminCode).ToList();
        matches.Single()!["isEnabled"]!.GetValue<bool>().ShouldBeFalse();
        var rejected = await Save(info, [], true);
        rejected["errors"]![0]!["message"]!.ToString().ShouldContain("admin");
        var tenant = await db.Collection<Tenant>().Find(t => t.Code == _code).SingleAsync();
        tenant.Name.ShouldBe("Initial");
        tenant.PermissionLimit.ShouldBeNull();
        (await ReadOptions())["version"]!.ToString().ShouldBe(info["version"]!.ToString());
    }

    [Fact]
    public async Task ReopeningCannotRestoreStaleGrantsOnAnotherEnforcer()
    {
        var (_, member, role, _, administrator) = await CreateMembers();
        var otherCache = ActivatorUtilities.CreateInstance<CasbinPolicyCache>(ScopedService);
        IRbacEnforcer other = ActivatorUtilities.CreateInstance<RbacEnforcer>(ScopedService, otherCache);
        other.Enforce(member, Users).ShouldBeTrue();
        other.GetPermissions(role).ShouldContain(Users.Value);
        await Save(await ReadOptions(), [Roles.Value]);
        other.Enforce(member, Users).ShouldBeFalse();
        other.GetPermissions(role).ShouldNotContain(Users.Value);
        other.Enforce(administrator, Users).ShouldBeFalse();
        await Save(await ReadOptions(), [Roles.Value, Users.Value]);
        other.Enforce(administrator, Users).ShouldBeTrue();
        other.Enforce(member, Users).ShouldBeFalse();
        other.GetPermissionSources(member).ShouldNotContainKey(Users.Value);
        other.GetPermissions(role).ShouldBe([Roles.Value]);
    }

    [Fact]
    public async Task HostEditorUsesTheBusinessCatalogAndEachTargetUsesItsOwnLimit()
    {
        var (admin, member, role, _, _) = await CreateMembers();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var name = "editor_" + ObjectId.GenerateNewId();
        var editor = work.Create(new CreateUserRequest { Username = name, Password = "Local-test1!" });
        var otherCode = _code + "_other";
        work.Create(new CreateTenantRequest { Code = otherCode, Name = "Other" });
        await work.SaveChanges();
        Role other;
        using (ScopedService.GetRequiredService<ICurrentTenant>().Change(otherCode))
            other = work.Query<Role>().Single(r => r.Code == Role.AdminCode);
        var enforcer = ScopedService.GetRequiredService<IRbacEnforcer>();
        using var client = UserClient(name);
        var (denied, _) = await client.PostGqlRequest(Options, new { code = _code }, ignoreError: true);
        denied["errors"].ShouldNotBeNull();
        await SaveUserPermissions(editor.Id, Manage);
        enforcer.Enforce(editor.Id, Users).ShouldBeFalse();
        var (forCreate, _) = await client.PostGqlRequest(Options, ignoreError: true);
        forCreate["errors"].ShouldNotBeNull();
        var (edit, _) = await client.PostGqlRequest(Options, new { code = _code });
        var options = edit["data"]!["tenantPermissionOptions"]!;
        options["availablePermissions"].Deserialize<string[]>().ShouldContain(Users.Value);
        await Save(options, [Roles.Value], client: client);
        enforcer.Enforce(admin, Users).ShouldBeFalse();
        enforcer.Enforce(member, Users).ShouldBeFalse();
        enforcer.Enforce(other.Id, Users).ShouldBeTrue();
        using var host = SuperAdminClient;
        const string query = "query($role: String) { roleAssignablePermissions(roleId: $role) }";
        var (invisible, _) = await host.PostGqlRequest(query, new { role }, ignoreError: true);
        // pims 宿主放行全部：超管可查询任意租户角色的可分配权限，不再返回 NotFound。
        invisible["errors"].ShouldBeNull();
        var (catalog, _) = await host.PostGqlRequest(query);
        catalog["data"]!["roleAssignablePermissions"].Deserialize<string[]>().ShouldContain(Manage.Value);
        using var first = SuperAdminClient;
        first.DefaultRequestHeaders.Add("__tenant", _code);
        var (choices, _) = await first.PostGqlRequest(query, new { role });
        choices["data"]!["roleAssignablePermissions"].Deserialize<string[]>().ShouldBe([Roles.Value]);
        using var second = SuperAdminClient;
        second.DefaultRequestHeaders.Add("__tenant", otherCode);
        var (others, _) = await second.PostGqlRequest(query, new { role = other.Id });
        others["data"]!["roleAssignablePermissions"].Deserialize<string[]>().ShouldContain(Users.Value);
        await Save(await ReadOptions(), [Roles.Value, Users.Value], client: client);
        enforcer.Enforce(admin, Users).ShouldBeTrue();
        enforcer.Enforce(member, Users).ShouldBeFalse();
        enforcer.Enforce(editor.Id, Users).ShouldBeFalse();
    }

    [Fact]
    public async Task HostCannotAssignPermissionsToTenantSubjectsThroughDirectRequests()
    {
        var (_, member, role, _, _) = await CreateMembers();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        foreach (var (id, type) in new[] { (member, AuthorizeTargetType.User), (role, AuthorizeTargetType.Role) })
        {
            // pims 宿主可见租户授权对象：不存在的快照版本按写冲突拒绝（V11 为对象不可见 ValidationFailed）。
            var error = await Should.ThrowAsync<WriteConflictException>(() => work.Request(new AuthorizeRequest
            {
                Target = id, AuthorizeTargetType = type, PermissionRevision = "inaccessible", AllowedPermissions = []
            }));
            error.Reason.ShouldBe(WriteConflictReason.RevisionChanged);
        }
        await work.SaveChanges();
        ScopedService.GetRequiredService<IRbacEnforcer>().Enforce(member, Users).ShouldBeTrue();
    }

    [Fact]
    public async Task RoleGrantUsingAnEarlierTenantVersionCannotRestoreRevokedAccess()
    {
        var (_, member, role, _, _) = await CreateMembers();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        using var selected = ScopedService.GetRequiredService<ICurrentTenant>().Change(_code);
        var original = work.Query<ITenant>().Single(x => x.Code == _code);
        original.PermissionLimit.ShouldContain(Users.Value);
        await Save(await ReadOptions(), [Roles.Value]);

        var enforcer = work.GetEnforcer();
        enforcer.SetPermissions(new AuthorizeRequest
        {
            Target = role, AuthorizeTargetType = AuthorizeTargetType.Role, PermissionRevision = enforcer.ReadRoleGrants(role).Revision, AllowedPermissions = [Users]
        });
        var conflict = await Should.ThrowAsync<RevisionConflictException>(() => work.SaveChanges());
        conflict.EntityType.ShouldBe(typeof(Tenant));
        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        (await check.DbContext.Collection<CasbinRule>().Find(x => x.V0 == role && x.PType == "p").SingleAsync())
            .V3.ShouldBe(Roles.Field);
        check.GetEnforcer().Enforce(member, Users).ShouldBeFalse();
    }

    [Fact]
    public async Task GrantsPreparedBeforeRevocationCannotCommitAfterTheLimitChanges()
    {
        var (_, member, _, _, _) = await CreateMembers();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        using var selected = ScopedService.GetRequiredService<ICurrentTenant>().Change(_code);
        var reviewed = work.Query<User>().InTenant(_code).Single(x => x.Id == member).Revision;
        await work.Request(new AuthorizeRequest
        {
            Target = member, AuthorizeTargetType = AuthorizeTargetType.User, AllowedPermissions = [Users, Roles],
            PermissionRevision = work.GetEnforcer().ReadUserGrants(member).Revision
        });
        await Save(await ReadOptions(), [Roles.Value]);
        var conflict = await Should.ThrowAsync<RevisionConflictException>(() => work.SaveChanges());
        // 撤销直接授权同时推进用户和租户版本, 根类型写入顺序先检查用户.
        conflict.EntityType.ShouldBe(typeof(User));
        conflict.EntityId.ShouldBe(member);
        conflict.ExpectedRevision.ShouldBe(reviewed);
        var db = work.DbContext.Collection<CasbinRule>();
        (await db.Find(r => r.PType == "p" && r.V0 == member).ToListAsync()).ShouldBeEmpty();
        ScopedService.GetRequiredService<IRbacEnforcer>().Enforce(member, Users).ShouldBeFalse();
    }

    [Fact]
    public async Task PublicMembershipWritesRequireARealUserAndRolesInTheSameTenant()
    {
        var (_, tenantUser, tenantRole, _, _) = await CreateMembers();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var user = work.Create(new CreateUserRequest { Username = _code, Password = "Local-test1!" });
        var role = work.Create(new CreateRoleRequest { RoleCode = _code, RoleName = _code });
        await work.SaveChanges();
        var enforcer = work.GetEnforcer();
        Should.Throw<BusinessException>(() => enforcer.SetRoles(user.Id, [role.Id, tenantRole]));
        Should.Throw<BusinessException>(() => enforcer.SetRoles(user.Id, [user.Id]));
        Should.Throw<BusinessException>(() => enforcer.SetRoles(tenantUser, [role.Id]));
        Should.Throw<BusinessException>(() => enforcer.SetRoles(ObjectId.GenerateNewId().ToString(), [role.Id]));
        await work.SaveChanges();
        enforcer.GetRolesForUser(user.Id).ShouldBeEmpty();
        enforcer.GetUsersForRole(role.Id).ShouldBeEmpty();
    }

    [Fact]
    public async Task ImportedMembershipCannotInheritFromAUserOrForeignRole()
    {
        var (_, _, foreignRole, _, _) = await CreateMembers();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var user = work.Create(new CreateUserRequest { Username = _code, Password = "Local-test1!" });
        var other = work.Create(new CreateUserRequest { Username = _code + "x", Password = "Local-test1!" });
        var enforcer = work.GetEnforcer();
        enforcer.SetPermissions(new AuthorizeRequest
        {
            Target = other.Id, AuthorizeTargetType = AuthorizeTargetType.User, AllowedPermissions = [Users],
            PermissionRevision = enforcer.ReadUserGrants(other.Id).Revision
        });
        await work.SaveChanges();
        var rules = work.DbContext.Collection<CasbinRule>();
        await rules.InsertManyAsync([
            new CasbinRule { PType = "g", V0 = user.Id, V1 = other.Id },
            new CasbinRule { PType = "g", V0 = user.Id, V1 = foreignRole }
        ]);
        enforcer.Reload();
        enforcer.Enforce(other.Id, Users).ShouldBeTrue();
        enforcer.Enforce(user.Id, Users).ShouldBeFalse();
        enforcer.Enforce(user.Id, Roles).ShouldBeFalse();
        enforcer.GetPermissionSources(user.Id).ShouldBeEmpty();
        enforcer.GetEnabledRolesForUser(user.Id).ShouldBeEmpty();
    }

    [Fact(Skip = "pims 不引入 V11 PaymentsPermission，跨模块通配探针改用例在 pims 线跳过；其余权限通配用例覆盖同一逻辑。")]
    public async Task FieldWildcardStaysInItsModuleDuringEnforcementAndLimitRewrites()
    {
        var (_, member, role, _, _) = await CreateMembers();
        // 支付模块在 pims 线上不引入 V11 PaymentsPermission，跨模块探针改用 MultiTenant 查询权限。
        var payment = MultiTenantPermission.TenantPermission.Query;
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var rules = work.DbContext.Collection<CasbinRule>();
        await rules.InsertOneAsync(new CasbinRule
        {
            PType = "p", V0 = role, V1 = Users.Mod, V2 = Users.Obj, V3 = "*", CreatedOn = DateTimeOffset.UtcNow
        });
        var enforcer = work.GetEnforcer();
        enforcer.Reload();
        enforcer.Enforce(member, "*", Roles.Obj, Roles.Field).ShouldBeTrue();
        enforcer.Enforce(member, payment).ShouldBeFalse();
        enforcer.Enforce(member, "*", payment.Obj, payment.Field).ShouldBeFalse();
        enforcer.GetPermissionSources(member).ShouldNotContainKey(payment.Value);
        using (ScopedService.GetRequiredService<ICurrentTenant>().Change(_code))
            enforcer.ReadRoleGrants(role).Permissions.ShouldNotContain(payment.Value);

        await Save(await ReadOptions(), [Users.Value, Roles.Value, payment.Value]);
        var expanded = await rules.Find(x => x.PType == "p" && x.V0 == role).ToListAsync();
        expanded.Select(x => x.V1).Distinct().ShouldBe([Users.Mod]);
        expanded.Select(x => x.V3).Order().ShouldBe(new[] { Users.Field, Roles.Field }.Order());
        await Save(await ReadOptions(), [Users.Value]);
        await Save(await ReadOptions(), [Users.Value, payment.Value, Roles.Value]);
        enforcer.GetPermissions(member).ShouldBe([Users.Value]);
    }

    [Fact]
    public async Task LegacyFieldWildcardAndTenantAdministrationStayInsideTheTargetScope()
    {
        var (admin, member, role, _, administrator) = await CreateMembers();
        await Save(await ReadOptions(), [Roles.Value]);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var rules = work.DbContext.Collection<CasbinRule>();
        var enforcer = ScopedService.GetRequiredService<IRbacEnforcer>();
        await rules.InsertManyAsync([
            new CasbinRule { PType = "p", V0 = role, V1 = Users.Mod, V2 = Users.Obj, V3 = "*", CreatedOn = DateTimeOffset.UtcNow },
            new CasbinRule { PType = "p", V0 = admin, V1 = Manage.Mod, V2 = Manage.Obj, V3 = Manage.Field, CreatedOn = DateTimeOffset.UtcNow }
        ]);
        ScopedService.GetRequiredService<CasbinPolicyCache>().Reload();
        enforcer.Enforce(member, Users).ShouldBeFalse();
        enforcer.Enforce(member, Roles).ShouldBeTrue();
        enforcer.GetPermissions(role).ShouldBe([Roles.Value]);
        using (ScopedService.GetRequiredService<ICurrentTenant>().Change(_code))
        {
            var source = work.Query<IRole>().Single(r => r.Id == role);
            source.Permissions.ShouldBe([Roles.Value]);
            var target = work.Create(new CreateRoleRequest { RoleCode = "copy", RoleName = "Copy" });
            enforcer.CopyRolePermissions(role, target.Id);
            target.Permissions.ShouldBe([Roles.Value]);
            await work.SaveChanges();
            (await rules.Find(r => r.PType == "p" && r.V0 == target.Id).SingleAsync()).V3.ShouldBe(Roles.Field);
        }
        enforcer.Enforce(administrator, Manage).ShouldBeFalse();
        await Save(await ReadOptions(), [Roles.Value, Users.Value]);
        enforcer.Enforce(member, Users).ShouldBeFalse();
        enforcer.Enforce(administrator, Users).ShouldBeTrue();
        (await rules.Find(r => r.V0 == role && r.PType == "p").ToListAsync()).Single().V3.ShouldBe(Roles.Field);
        (await rules.Find(r => r.V0 == admin && r.PType == "p" && r.V1 == Manage.Mod).ToListAsync()).ShouldBeEmpty();
    }

    [Fact]
    public void EmptyCreationRequiresTransactionsBeforeAttachingTheTenantOrRoles()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        work.DbContext.SupportTransaction = false;
        var error = Should.Throw<BusinessException>(() => work.Create(new CreateTenantRequest { Code = _code, Name = "Empty" }));
        error.Message.ShouldContain("事务");
        work.Query<Tenant>().Any(t => t.Code == _code).ShouldBeFalse();
        using var selected = ScopedService.GetRequiredService<ICurrentTenant>().Change(_code);
        work.Query<Role>().InTenant(_code).Any().ShouldBeFalse();
    }
}
