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
    public async Task RoleAvailabilitySuspendsGrantsWithoutLosingAssignmentsOrOtherSources()
    {
        var (roleId, userId, username) = await CreateMember();
        await Authorize(roleId, "Role", QueryUsers);
        await Authorize(userId, "User", QueryRoles);
        using var admin = SuperAdminClient;
        using var member = UserClient(username);
        var enforcer = RootService.GetRequiredService<IRbacEnforcer>();

        async Task AssertAccess(bool active)
        {
            var (me, _) = await member.PostGqlRequest("query { myPermissions }");
            var grants = me["data"]!["myPermissions"].Deserialize<string[]>().ShouldNotBeNull();
            grants.Contains(QueryUsers.Value).ShouldBe(active);
            grants.ShouldContain(QueryRoles.Value);
            enforcer.Enforce(userId, QueryUsers).ShouldBe(active);
            enforcer.Enforce(userId, QueryRoles).ShouldBeTrue();
            var (list, _) = await member.PostGqlRequest("query { users(take: 1) { totalCount } }", ignoreError: !active);
            (list["errors"] == null).ShouldBe(active);
            var (details, _) = await admin.PostGqlRequest(Details, new { userId });
            var detail = ReadDetails(details).Single(x => x.Permission == QueryUsers.Value);
            detail.Granted.ShouldBe(active);
            detail.Roles.Any(x => x.Id == roleId).ShouldBe(active);
            using var read = RootService.CreateScope();
            var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = work.Query<IRole>().Single(x => x.Id == roleId);
            role.IsEnabled.ShouldBe(active);
            role.Permissions.ShouldContain(QueryUsers.Value);
            role.Users.Any(x => x.Id == userId).ShouldBeTrue();
            work.Query<IUser>().Single(x => x.Id == userId).RoleIds.ShouldContain(roleId);
        }

        await AssertAccess(true);
        const string update = "mutation($id: String!, $enabled: Boolean!) { updateRole(request: { id: $id, isEnabled: $enabled }) { id } }";
        await admin.PostGqlRequest(update, new { id = roleId, enabled = false });
        await AssertAccess(false);
        enforcer.Reload();
        await AssertAccess(false);
        await admin.PostGqlRequest(update, new { id = roleId, enabled = true });
        await AssertAccess(true);
    }

    [Theory]
    [InlineData("deleteRole")]
    [InlineData("deleteOrg")]
    public async Task BatchDeletionRetainsEarlierRecordsAndGrantsWhenAMemberBlocksDeletion(string field)
    {
        var roles = field == "deleteRole";
        string first, second, userId;
        var suffix = ObjectId.GenerateNewId().ToString();
        var one = "empty" + suffix;
        var two = "assigned" + suffix;
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            if (roles)
            {
                first = (await work.Request(new CreateRoleRequest { RoleCode = one, RoleName = one })).Id;
                second = (await work.Request(new CreateRoleRequest { RoleCode = two, RoleName = two })).Id;
            }
            else
            {
                first = (await work.Request(CreateOrgRequest.New(one, one, OrgTypeEnum.Default))).Id;
                second = (await work.Request(CreateOrgRequest.New(two, two, OrgTypeEnum.Default))).Id;
            }
            userId = (await work.Request(new CreateUserRequest
            {
                Username = "member" + suffix, Password = "Member-1!",
                RoleIds = roles ? [second] : [], OrgCodes = roles ? [] : [two]
            })).Id;
            await work.SaveChanges();
        }

        if (roles) await Authorize(first, "Role", QueryUsers);
        using var client = SuperAdminClient;
        var (result, _) = await client.PostGqlRequest($"mutation($ids: [String!]!) {{ {field}(ids: $ids) }}",
            new { ids = new[] { first, second } }, ignoreError: true);
        ErrorCode(result).ShouldBe("VALIDATION_ERROR");
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var member = saved.Query<IUser>().Single(u => u.Id == userId);
        if (roles)
        {
            saved.Query<IRole>().Count(r => r.Id == first || r.Id == second).ShouldBe(2);
            member.RoleIds.ShouldContain(second);
            RootService.GetRequiredService<IRbacEnforcer>().Enforce(first, QueryUsers).ShouldBeTrue();
        }
        else
        {
            saved.Query<IOrg>().Count(o => o.Id == first || o.Id == second).ShouldBe(2);
            member.OrgCodes.ShouldContain(two);
        }
    }

    [Fact]
    public async Task AnonymousChangePasswordMustRejectInsteadOfReturningSuccess()
    {
        using var client = AnonymousClient;
        var (result, _) = await client.PostGqlRequest(
            """mutation { changePassword(request: { originPassword: "password", newPassword: "replacement" }) }""",
            new { }, ignoreError: true);
        result["errors"].ShouldNotBeNull();
        ErrorCode(result).ShouldBeOneOf("AUTH_NOT_AUTHENTICATED", "AUTH_NOT_AUTHORIZED");
        (result["data"]?["changePassword"]).ShouldBeNull();
    }

    [Fact]
    public async Task DeleteRoleRequiresNoMembersAndRemovesItsGrants()
    {
        var (roleId, userId, _) = await CreateMember();
        await Authorize(roleId, "Role", QueryRoles);
        using var admin = SuperAdminClient;
        const string delete = "mutation($id: String!) { deleteRole(ids: [$id]) }";
        var (blocked, _) = await admin.PostGqlRequest(delete, new { id = roleId }, ignoreError: true);
        blocked["errors"].ShouldNotBeNull();
        await admin.PostGqlRequest("mutation($id: String!) { editUser(request: { id: $id, roleIds: [] }) { id } }",
            new { id = userId });
        var (removed, _) = await admin.PostGqlRequest(delete, new { id = roleId });
        removed["data"]!["deleteRole"]!.GetValue<bool>().ShouldBeTrue();
        using var read = RootService.CreateScope();
        var uow = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        uow.Query<IRole>().Any(x => x.Id == roleId).ShouldBeFalse();
        uow.DbContext.Collection<CasbinRule>().Find(x => x.V0 == roleId || x.PType == "g" && x.V1 == roleId)
            .ToList().ShouldBeEmpty();
        RootService.GetRequiredService<IRbacEnforcer>().Enforce(roleId, QueryRoles).ShouldBeFalse();
    }

    [Theory]
    [InlineData("query { orgs(take: 1) { totalCount } }")]
    [InlineData("mutation { updateOrg(request: { id: \"ID\", name: \"other\" }) { id } }")]
    [InlineData("mutation { moveOrg(request: { id: \"ID\", newParentOrgCode: \"\" }) }")]
    [InlineData("mutation { importOrg(request: { orgItems: [] }) { id } }")]
    [InlineData("mutation { deleteOrg(ids: [\"ID\"]) }")]
    [InlineData("mutation { updateRole(request: { id: \"ROLE\", name: \"other\" }) { id } }")]
    [InlineData("mutation { deleteRole(ids: [\"ID\"]) }")]
    [InlineData("mutation { setRoleDefault(request: { roleId: \"ROLE\" }) }")]
    [InlineData("mutation { copyRole(request: { fromRoleCode: \"NAME\" }) { id } }")]
    [InlineData("mutation { assignRoles(request: { userIds: [\"ID\"], roles: [] }) }")]
    [InlineData("mutation { assignOrgs(request: { userOrgsMap: [{ userId: \"ID\", orgCodes: [] }] }) }")]
    [InlineData("mutation { resetUserPassword(request: { userId: \"ID\", password: \"test-1!\" }) { id } }")]
    [InlineData("mutation { deleteUser(ids: [\"ID\"]) }")]
    [InlineData("mutation { importUsers(request: { rows: [] }) { createdCount } }")]
    [InlineData("query { previewUserImport(request: { rows: [] }) { createdCount } }")]
    public async Task UngrantedIdentityOperationIsRejectedBeforeReadingOrChangingData(string operation)
    {
        var (role, id, name) = await CreateMember();
        using var member = UserClient(name);
        var (result, _) = await member.PostGqlRequest(operation.Replace("ID", id).Replace("ROLE", role).Replace("NAME", name),
            new { }, ignoreError: true);
        ErrorCode(result).ShouldBe("AUTH_NOT_AUTHORIZED");
        using var read = RootService.CreateScope();
        var uow = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        uow.Query<IUser>().Single(x => x.Id == id).RoleIds.ShouldContain(role);
        uow.Query<IRole>().Single(x => x.Id == role).Name.ShouldBe(name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangingDefaultThroughRoleFormsRequiresTheSeparatePermission(bool create)
    {
        var (id, editor, username) = await CreateMember();
        var code = "default" + ObjectId.GenerateNewId();
        var operation = create
            ? $$"""mutation { createRole(request: { roleCode: "{{code}}", roleName: "{{code}}", isDefault: true }) { id isDefault } }"""
            : $$"""mutation { updateRole(request: { id: "{{id}}", isDefault: false }) { id isDefault } }""";
        var basic = create ? IdentityPermission.RolePermission.Create : IdentityPermission.RolePermission.Edit;
        await Authorize(editor, "User", basic);
        using var member = UserClient(username);
        var (denied, _) = await member.PostGqlRequest(operation, new { }, ignoreError: true);
        denied["errors"].ShouldNotBeNull();
        ErrorCode(denied).ShouldBe("AUTH_NOT_AUTHORIZED");

        await Authorize(editor, "User", basic, IdentityPermission.RolePermission.SetDefault);
        var (allowed, _) = await member.PostGqlRequest(operation);
        var result = allowed["data"]![create ? "createRole" : "updateRole"]!;
        var roleId = result["id"]!.GetValue<string>();
        result["isDefault"]!.GetValue<bool>().ShouldBe(create);
        using var read = RootService.CreateScope();
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Query<IRole>().Single(x => x.Id == roleId).IsDefault.ShouldBe(create);
    }

    [Theory]
    [InlineData("createUser")]
    [InlineData("importUsers")]
    [InlineData("previewUserImport")]
    public async Task UserCreationRequiresEachRelationshipGrantWhenSpecified(string field)
    {
        var (_, actor, name) = await CreateMember();
        var (roleId, _, roleCode) = await CreateMember();
        var code = "org" + ObjectId.GenerateNewId();
        using (var seed = RootService.CreateScope())
        {
            var work = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Attach(new Org(code, code));
            await work.SaveChanges();
        }

        var username = "new" + ObjectId.GenerateNewId();
        var password = "Initial123!".ToMd5();
        var orgCodes = new[] { code };
        var create = field == "createUser";
        var preview = field == "previewUserImport";
        var basic = create ? IdentityPermission.UserPermission.Create : IdentityPermission.UserPermission.Import;
        var operation = create
            ? "mutation($request: CreateUserRequest!) { createUser(request: $request) { id } }"
            : (preview ? "query" : "mutation") + "($request: ImportUsersRequest!) { " + field + "(request: $request) { createdCount errors { message } } }";
        object request = create
            ? new { username, password, orgCodes, roleIds = new[] { roleId } }
            : new { rows = new[] { new { rowNumber = 2, username, password, orgCodes, roleCodes = new[] { roleCode } } } };
        using var member = UserClient(name);
        foreach (var single in new[] { IdentityPermission.UserPermission.AssignOrgs, IdentityPermission.UserPermission.AssignRoles })
        {
            await Authorize(actor, "User", basic, single);
            var (rejected, _) = await member.PostGqlRequest(operation, new { request }, ignoreError: true);
            rejected["errors"].ShouldNotBeNull();
            ErrorCode(rejected).ShouldBe("AUTH_NOT_AUTHORIZED");
        }

        await Authorize(actor, "User", basic, IdentityPermission.UserPermission.AssignOrgs, IdentityPermission.UserPermission.AssignRoles);
        var (accepted, _) = await member.PostGqlRequest(operation, new { request });
        if (!create) accepted["data"]![field]!["errors"]!.AsArray().ShouldBeEmpty();
        using var read = RootService.CreateScope();
        var created = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().SingleOrDefault(x => x.Username == username);
        if (preview) created.ShouldBeNull();
        else
        {
            created.ShouldNotBeNull().RoleIds.ShouldContain(roleId);
            created.OrgCodes.ShouldContain(code);
        }
    }

    [Fact]
    public async Task CreatingAnOrgWithAMemberAlsoRequiresAssignmentPermission()
    {
        var (_, creator, name) = await CreateMember();
        var (_, target, _) = await CreateMember();
        var code = "team" + ObjectId.GenerateNewId();
        var basic = IdentityPermission.OrgPermission.Create;
        await Authorize(creator, "User", basic);
        using var client = UserClient(name);
        const string mutation = "mutation($request: CreateOrgRequest!) { createOrg(request: $request) { id } }";
        await client.PostGqlRequest(mutation, new { request = new { code = code + "1", name = "空组织" } });
        var request = new { code, name = "指定成员", createUserId = target };
        var (denied, _) = await client.PostGqlRequest(mutation, new { request }, ignoreError: true);
        denied["errors"].ShouldNotBeNull();
        ErrorCode(denied).ShouldBe("AUTH_NOT_AUTHORIZED");

        await Authorize(creator, "User", basic, IdentityPermission.UserPermission.AssignOrgs);
        await client.PostGqlRequest(mutation, new { request });
        using var read = RootService.CreateScope();
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Query<IUser>().Single(x => x.Id == target).OrgCodes.ShouldBe([code]);
    }

    [Fact]
    public async Task EditingUserDoesNotGrantAssignmentOrHiddenAccountAccess()
    {
        var (_, editor, username) = await CreateMember();
        var (role, target, _) = await CreateMember();
        await Authorize(editor, "User", IdentityPermission.UserPermission.Edit);
        using var member = UserClient(username);
        const string edit = "mutation($request: EditUserRequest!) { editUser(request: $request) { id } }";
        await member.PostGqlRequest(edit, new { request = new { id = target, nickname = "可编辑" } });
        foreach (var request in new object[] {
            new { id = target, roleIds = Array.Empty<string>() },
            new { id = target, orgCodes = Array.Empty<string>() },
            new { id = GeexConstants.SuperAdminId, nickname = "不可见" }
        })
        {
            var (rejected, _) = await member.PostGqlRequest(edit, new { request }, ignoreError: true);
            rejected["errors"].ShouldNotBeNull();
        }
        using var read = RootService.CreateScope();
        var row = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().Single(x => x.Id == target);
        row.Nickname.ShouldBe("可编辑");
        row.RoleIds.ShouldContain(role);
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
