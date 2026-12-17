using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Gql;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class AuthorizationChangesTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static readonly AppPermission QueryUsers = IdentityPermission.UserPermission.Query;
    private static readonly AppPermission QueryRoles = IdentityPermission.RolePermission.Query;

    private async Task<(string roleId, string userId, string username)> CreateMember()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var name = "grants" + ObjectId.GenerateNewId();
        var role = await work.Request(new CreateRoleRequest { RoleCode = name, RoleName = name });
        var user = await work.Request(new CreateUserRequest
        {
            Username = name, Nickname = name, Password = "Local-test-1", RoleIds = [role.Id]
        });
        await work.SaveChanges();
        return (role.Id, user.Id, name);
    }

    private const string Details = """
        query($userId: String!) {
            userPermissionDetails(userId: $userId) {
                permission granted direct superAdmin global roles { id name }
            }
        }
        """;
    private const string Preview = """
        query($roleId: String, $allowedPermissions: [AppPermission!]!) {
            rolePermissionPreview(roleId: $roleId, allowedPermissions: $allowedPermissions) {
                before added removed memberCount affectedUsers { id username added removed }
            }
        }
        """;

    private static RolePermissionChange ReadPreview(JsonNode response) =>
        response["data"]!["rolePermissionPreview"].Deserialize<RolePermissionChange>(JsonSerializerOptions.Web).ShouldNotBeNull();

    private static UserPermissionDetail[] ReadDetails(JsonNode response) =>
        response["data"]!["userPermissionDetails"].Deserialize<UserPermissionDetail[]>(JsonSerializerOptions.Web).ShouldNotBeNull();

    private static string ErrorCode(JsonNode response) =>
        response["errors"]![0]!["extensions"]!["code"]!.GetValue<string>();

    private async Task Authorize(string target, string authorizeTargetType, params AppPermission[] permissions)
    {
        using var admin = SuperAdminClient;
        var (data, _) = await admin.PostGqlRequest("mutation($request: AuthorizeRequest!) { authorize(request:$request) }",
            new { request = new { target, authorizeTargetType, allowedPermissions = permissions.Select(x => x.Value).ToArray() } });
        data["data"]!["authorize"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task Preview_does_not_grant_access_and_real_requests_follow_committed_grants()
    {
        var (roleId, userId, username) = await CreateMember();
        using var admin = SuperAdminClient;
        using var member = UserClient(username);
        var permission = AuthorizationPermission.Authorize;
        var input = new { roleId, allowedPermissions = new[] { permission.Value, QueryUsers.Value } };
        var (denied, _) = await member.PostGqlRequest(Preview, input, ignoreError: true);
        ErrorCode(denied).ShouldBe("AUTH_NOT_AUTHORIZED");

        await Authorize(userId, "User", QueryUsers);
        var (data, _) = await admin.PostGqlRequest(Preview, input);
        var change = ReadPreview(data);
        change.Before.Length.ShouldBe(0);
        change.Added.Length.ShouldBe(2);
        change.MemberCount.ShouldBe(1);
        var impact = change.AffectedUsers.Single();
        impact.Id.ShouldBe(userId);
        impact.Username.ShouldBe(username);
        impact.Added.Single().ShouldBe(permission.Value);

        async Task AssertAccess(bool allowed)
        {
            var (me, _) = await member.PostGqlRequest("query { myPermissions }");
            var permissions = me["data"]!["myPermissions"].Deserialize<string[]>().ShouldNotBeNull();
            permissions.Contains(permission.Value).ShouldBe(allowed);
            permissions.Count(x => x == QueryUsers.Value).ShouldBe(1);
            var (actual, _) = await member.PostGqlRequest(Details, new { userId }, ignoreError: !allowed);
            if (!allowed)
            {
                ErrorCode(actual).ShouldBe("AUTH_NOT_AUTHORIZED");
                return;
            }
            var rows = ReadDetails(actual).ToDictionary(x => x.Permission);
            rows[QueryUsers.Value].Granted.ShouldBeTrue();
            rows[QueryUsers.Value].Direct.ShouldBeTrue();
            rows[QueryUsers.Value].Roles.Single().Id.ShouldBe(roleId);
            rows[permission.Value].Granted.ShouldBeTrue();
            rows[permission.Value].Direct.ShouldBeFalse();
            rows[permission.Value].Roles.Single().Name.ShouldBe(username);
            rows[QueryRoles.Value].Granted.ShouldBeFalse();
        }

        await AssertAccess(false);
        await Authorize(roleId, "Role", permission, QueryUsers, QueryUsers);
        await AssertAccess(true);
        var (removal, _) = await admin.PostGqlRequest(Preview, new { roleId, allowedPermissions = Array.Empty<string>() });
        var preview = ReadPreview(removal);
        preview.Before.Length.ShouldBe(2);
        preview.Removed.Length.ShouldBe(2);
        preview.AffectedUsers.Single().Removed.Single().ShouldBe(permission.Value);
        await AssertAccess(true);
        await Authorize(roleId, "Role");
        await AssertAccess(false);
    }

    [Fact]
    public async Task Preview_excludes_members_with_the_same_permission_through_another_role()
    {
        var (roleId, userId, _) = await CreateMember();
        var (other, _, _) = await CreateMember();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = work.Query<IUser>().Single(x => x.Id == userId);
        await user.AssignRoles(roleId, other);
        await work.SaveChanges();
        await Authorize(roleId, "Role", QueryRoles);
        await Authorize(other, "Role", QueryRoles);
        using var admin = SuperAdminClient;
        var (data, _) = await admin.PostGqlRequest(Preview, new { roleId, allowedPermissions = Array.Empty<string>() });
        var change = ReadPreview(data);
        change.MemberCount.ShouldBe(1);
        change.AffectedUsers.Count.ShouldBe(0);
        var (details, _) = await admin.PostGqlRequest(Details, new { userId });
        var row = ReadDetails(details).Single(x => x.Permission == QueryRoles.Value);
        row.Roles.Count.ShouldBe(2);
        row.Direct.ShouldBeFalse();
    }

    [Fact]
    public async Task User_details_role_preview_and_authorization_respect_tenant_visibility()
    {
        var (roleId, userId, _) = await CreateMember();
        var code = "scope" + ObjectId.GenerateNewId();
        using var admin = SuperAdminClient;
        await admin.PostGqlRequest("mutation($code: String!) { createTenant(request:{code:$code, name:$code}) { id } }", new { code });
        admin.DefaultRequestHeaders.Add("__tenant", code);
        var (details, _) = await admin.PostGqlRequest(Details, new { userId }, ignoreError: true);
        ErrorCode(details).ShouldBe("VALIDATION_ERROR");
        var (preview, _) = await admin.PostGqlRequest(Preview,
            new { roleId, allowedPermissions = Array.Empty<string>() }, ignoreError: true);
        ErrorCode(preview).ShouldBe("VALIDATION_ERROR");

        foreach (var (type, target) in new[] { ("Role", roleId), ("User", userId) })
        {
            var request = new { target, authorizeTargetType = type, allowedPermissions = new[] { QueryUsers.Value } };
            var (result, _) = await admin.PostGqlRequest("mutation($request: AuthorizeRequest!) { authorize(request:$request) }",
                new { request }, ignoreError: true);
            result["errors"].ShouldNotBeNull();
            ErrorCode(result).ShouldBe("VALIDATION_ERROR");
        }
        RootService.GetRequiredService<IRbacEnforcer>().Enforce(userId, QueryUsers).ShouldBeFalse();
    }

    [Fact]
    public async Task New_role_preview_and_super_admin_explanation_use_the_permission_catalog()
    {
        using var admin = SuperAdminClient;
        var (preview, _) = await admin.PostGqlRequest(Preview, new { allowedPermissions = new[] { QueryUsers.Value } });
        var change = ReadPreview(preview);
        change.Added.Single().ShouldBe(QueryUsers.Value);
        change.MemberCount.ShouldBe(0);
        change.AffectedUsers.Count.ShouldBe(0);
        var (details, _) = await admin.PostGqlRequest(Details, new { userId = GeexConstants.SuperAdminId });
        var rows = ReadDetails(details);
        rows.Length.ShouldBeGreaterThan(0);
        rows.All(row => row.SuperAdmin && row.Granted).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Role_permission_writes_follow_the_outer_transaction(bool commit)
    {
        var (role, user, _) = await CreateMember();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        var collection = work.DbContext.Collection<CasbinRule>();
        Task<long> Policies() => collection.CountDocumentsAsync(x => x.PType == "p" && x.V0 == role);
        enforcer.Enforce(user, QueryUsers).ShouldBeFalse();
        _ = work.StartExplicitTransaction();
        await work.Request(new AuthorizeRequest
        {
            Target = role, AuthorizeTargetType = AuthorizeTargetType.Role, AllowedPermissions = [QueryUsers]
        });
        await work.SaveChanges();
        var visible = enforcer.Enforce(user, QueryUsers);
        var count = await Policies();
        if (commit) await work.CommitExplicitTransaction();
        else await work.DbContext.AbortTransactionAsync();
        visible.ShouldBeFalse();
        count.ShouldBe(0);
        enforcer.Enforce(user, QueryUsers).ShouldBe(commit);
        (await Policies()).ShouldBe(commit ? 1 : 0);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task HostPermissionSourcesAndPreviewIncludeLegacyHostRecords(bool legacyRole, bool missingField)
    {
        var (roleId, userId, username) = await CreateMember();
        var permission = AuthorizationPermission.Authorize;
        await Authorize(roleId, "Role", permission);
        using var member = UserClient(username);
        using var admin = SuperAdminClient;
        using (var scope = RootService.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
            var updated = legacyRole
                ? await db.Collection<Role>().UpdateOneAsync(x => x.Id == roleId, missingField
                    ? Builders<Role>.Update.Unset(x => x.TenantCode)
                    : Builders<Role>.Update.Set(x => x.TenantCode, (string?)null))
                : await db.Collection<User>().UpdateOneAsync(x => x.Id == userId, missingField
                    ? Builders<User>.Update.Unset(x => x.TenantCode)
                    : Builders<User>.Update.Set(x => x.TenantCode, (string?)null));
            updated.ModifiedCount.ShouldBe(1);
        }

        var (details, _) = await member.PostGqlRequest(Details, new { userId });
        details["errors"].ShouldBeNull();
        var row = ReadDetails(details).Single(x => x.Permission == permission.Value);
        var (result, _) = await admin.PostGqlRequest(Preview, new { roleId, allowedPermissions = Array.Empty<string>() });
        result["errors"].ShouldBeNull();
        var preview = ReadPreview(result);
        await TestExtensions.WriteBusinessEvidence(nameof(HostPermissionSourcesAndPreviewIncludeLegacyHostRecords),
            new { legacyRole, missingField, userId, roleId, row, preview });
        row.Granted.ShouldBeTrue();
        row.Roles.Select(x => x.Id).ShouldBe([roleId]);
        preview.MemberCount.ShouldBe(1);
        var affected = preview.AffectedUsers.Single();
        affected.Id.ShouldBe(userId);
        affected.Removed.ShouldBe([permission.Value]);

        await Authorize(roleId, "Role");
        var (denied, _) = await member.PostGqlRequest(Details, new { userId }, ignoreError: true);
        ErrorCode(denied).ShouldBe("AUTH_NOT_AUTHORIZED");
    }

    [Fact]
    public async Task CopyRoleResolvesTheTargetInTheCurrentTenant()
    {
        var (sourceId, _, fromRoleCode) = await CreateMember();
        await Authorize(sourceId, "Role", QueryUsers);
        var tenant = "tenant" + ObjectId.GenerateNewId();
        var toRoleCode = "target" + ObjectId.GenerateNewId();
        string foreignId;
        using (var scope = RootService.CreateScope())
        {
            using var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            foreignId = (await work.Request(new CreateRoleRequest { RoleCode = toRoleCode, RoleName = toRoleCode })).Id;
            await work.SaveChanges();
        }
        await Authorize(foreignId, "Role", QueryRoles);

        using var admin = SuperAdminClient;
        var (response, _) = await admin.PostGqlRequest("""
            mutation($request: CopyRoleRequest!) { copyRole(request: $request) { id code } }
            """, new { request = new { fromRoleCode, toRoleCode } });
        response["errors"].ShouldBeNull();
        var copiedId = response["data"]!["copyRole"]!["id"]!.GetValue<string>();
        using var read = RootService.CreateScope();
        var roles = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>().Where(x => x.Code == toRoleCode).ToList();
        await TestExtensions.WriteBusinessEvidence(nameof(CopyRoleResolvesTheTargetInTheCurrentTenant),
            new { sourceId, foreignId, copiedId, roles = roles.Select(x => new { x.Id, x.TenantCode, x.Permissions }) });
        copiedId.ShouldNotBe(foreignId);
        roles.Single(x => x.Id == foreignId).Permissions.ShouldBe([QueryRoles.Value]);
        var copy = roles.Single(x => x.Id == copiedId);
        copy.TenantCode.ShouldBeNullOrEmpty();
        copy.Permissions.ShouldBe([QueryUsers.Value]);
    }

    [Fact]
    public async Task WildcardPreviewMatchesTheRegisteredPermissionsLostAfterSave()
    {
        var (roleId, userId, username) = await CreateMember();
        await Authorize(userId, "User", QueryRoles);
        using var scope = RootService.CreateScope();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        const string policy = "identity_query_*";
        await enforcer.SetPermissionsAsync(roleId, [policy]);
        using var admin = SuperAdminClient;
        using var member = UserClient(username);

        async Task<string[]> CurrentKeys()
        {
            var (result, _) = await member.PostGqlRequest("query { myPermissions }");
            return result["data"]!["myPermissions"].Deserialize<string[]>().ShouldNotBeNull();
        }

        var current = await CurrentKeys();
        var (data, _) = await admin.PostGqlRequest(Preview, new { roleId, allowedPermissions = Array.Empty<string>() });
        var preview = ReadPreview(data);
        enforcer.Enforce(userId, QueryUsers).ShouldBeTrue();
        await Authorize(roleId, "Role");
        var remaining = await CurrentKeys();
        await TestExtensions.WriteBusinessEvidence(nameof(WildcardPreviewMatchesTheRegisteredPermissionsLostAfterSave),
            new { roleId, userId, current, preview, remaining });

        enforcer.Enforce(userId, QueryUsers).ShouldBeFalse();
        enforcer.Enforce(userId, QueryRoles).ShouldBeTrue();
        var affected = preview.AffectedUsers.Single();
        affected.Id.ShouldBe(userId);
        affected.Removed.ShouldContain(QueryUsers.Value);
        affected.Removed.ShouldNotContain(QueryRoles.Value);
        preview.Before.ShouldContain(QueryUsers.Value);
        preview.Before.ShouldNotContain(policy);
        current.ShouldContain(QueryUsers.Value);
        current.ShouldNotContain(policy);
        affected.Removed.Order().ShouldBe(current.Except(remaining).Order());
    }

    [Fact]
    public async Task CopyRoleKeepsStoredWildcardOutOfPermissionCatalog()
    {
        var (sourceId, _, sourceCode) = await CreateMember();
        var (targetId, userId, targetCode) = await CreateMember();
        using var scope = RootService.CreateScope();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        const string policy = "identity_query_*";
        await enforcer.SetPermissionsAsync(sourceId, [policy]);
        AppPermission.DynamicValues.Any(x => x.Value == policy).ShouldBeFalse();

        await work.Request(CopyRoleRequest.New(sourceCode, targetCode));
        await work.SaveChanges();
        var copied = enforcer.GetImplicitPermissionsForUser(targetId);
        var catalogued = AppPermission.DynamicValues.Any(x => x.Value == policy);
        await TestExtensions.WriteBusinessEvidence(nameof(CopyRoleKeepsStoredWildcardOutOfPermissionCatalog),
            new { sourceId, targetId, userId, policy, copied, catalogued });
        copied.ShouldBe([policy]);
        enforcer.Enforce(userId, QueryUsers).ShouldBeTrue();
        catalogued.ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopiedPermissionsFollowTheOuterTransaction(bool commit)
    {
        var (sourceId, _, sourceCode) = await CreateMember();
        var (targetId, userId, targetCode) = await CreateMember();
        await Authorize(sourceId, "Role", QueryUsers);
        await Authorize(targetId, "Role", QueryRoles);
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        var rules = work.DbContext.Collection<CasbinRule>();
        Task<List<string>> PersistedFields() => rules.Find(x => x.PType == "p" && x.V0 == targetId)
            .Project(x => x.V3).ToListAsync();
        _ = work.StartExplicitTransaction();
        var copied = await work.Request(CopyRoleRequest.New(sourceCode, targetCode));
        await work.SaveChanges();
        var before = await PersistedFields();
        var visible = enforcer.Enforce(userId, QueryUsers);
        if (commit) await work.CommitExplicitTransaction();
        else await work.DbContext.AbortTransactionAsync();
        var after = await PersistedFields();
        await TestExtensions.WriteBusinessEvidence(nameof(CopiedPermissionsFollowTheOuterTransaction),
            new { commit, sourceId, targetId, userId, before, visible, after });
        copied.Id.ShouldBe(targetId);
        before.ShouldBe([QueryRoles.Field]);
        visible.ShouldBeFalse();
        after.ShouldBe([commit ? QueryUsers.Field : QueryRoles.Field]);
        enforcer.Enforce(userId, QueryUsers).ShouldBe(commit);
        enforcer.Enforce(userId, QueryRoles).ShouldBe(!commit);
    }
}
