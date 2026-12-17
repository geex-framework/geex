using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class IdentityTenantRelationsTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private sealed record Member(string Id, string RootId, string ChildId, string RoleId, string ExtraCode);
    private static string Code() => $"t{Guid.NewGuid():N}";

    private async Task<Member> Seed(string code, string? tenant)
    {
        using var scope = ScopedService.CreateScope();
        using var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var root = new Org(code, "总部");
        var child = new Org(code + ".leaf", "分部");
        var extra = new Org(Code(), "独有组织");
        var role = new Role(Code());
        uow.Attach(root);
        uow.Attach(child);
        uow.Attach(extra);
        uow.Attach(role);
        var user = await uow.Request(new CreateUserRequest
        {
            Username = Code(), Password = "Password123!".ToMd5(), OrgCodes = [code, child.Code], RoleIds = [role.Id]
        });
        await uow.SaveChanges();
        return new Member(user.Id, root.Id, child.Id, role.Id, extra.Code);
    }

    private void Verify(Member member, params string[] codes)
    {
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = uow.Query<IUser>().Single(x => x.Id == member.Id);
        saved.OrgCodes.ShouldBe(codes);
        saved.RoleIds.ShouldBe([member.RoleId]);
    }

    [Fact]
    public async Task NoHttpIdentityKeepsOrganizationAndTenantFilters()
    {
        async Task<string> Create(string tenantCode, string? orgCode)
        {
            using var scope = RootService.CreateScope();
            using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantCode);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var entity = work.Attach(new FlowSubmitTestEntity { OrgCode = orgCode });
            await work.SaveChanges();
            return entity.Id;
        }

        var local = Code();
        var shared = await Create(local, null);
        var restricted = await Create(local, Code());
        var foreign = await Create(Code(), null);
        var ids = new[] { shared, restricted, foreign };

        using var read = RootService.CreateScope();
        using var context = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(local);
        var user = read.ServiceProvider.GetRequiredService<ICurrentUser>();
        var uow = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        string[] VisibleIds() => uow.Query<FlowSubmitTestEntity>().Where(x => ids.Contains(x.Id))
            .Select(x => x.Id).ToArray();

        user.ClaimsIdentity.ShouldBeNull();
        string[] asAdmin;
        using (user.Change(GeexConstants.SuperAdminId))
            asAdmin = VisibleIds();
        var restored = VisibleIds();
        await TestExtensions.WriteBusinessEvidence(nameof(NoHttpIdentityKeepsOrganizationAndTenantFilters),
            new { shared, restricted, foreign, asAdmin, restored });
        asAdmin.ShouldBe([shared, restricted], ignoreOrder: true);
        restored.ShouldBe([shared]);
        user.GetOrgCodes().ShouldBeEmpty();
    }

    [Fact]
    public async Task BatchReadResolvesEachUsersOwnOrganizations()
    {
        var code = Code();
        var members = new[] { await Seed(code, null), await Seed(code, Code()), await Seed(code, Code()) };
        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest("""
            query($ids: [String!]!) {
                users(filter: { id: { in: $ids } }) { items { id orgs { id directSubOrgs { id } } } }
            }
            """, new { ids = members.Select(m => m.Id).ToArray() });
        var users = response["data"]!["users"]!["items"]!.AsArray();
        foreach (var member in members)
        {
            var orgs = users.Single(x => (string)x!["id"]! == member.Id)!["orgs"]!.AsArray();
            orgs.Select(o => (string)o!["id"]!).ShouldBe([member.RootId, member.ChildId], ignoreOrder: true);
            var root = orgs.Single(o => (string)o!["id"]! == member.RootId)!;
            root["directSubOrgs"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe(member.ChildId);
        }
    }

    [Fact]
    public async Task HostNullAndEmptyTenantReferencesResolveTogether()
    {
        var code = Code();
        var a = await Seed(code, null);
        var b = await Seed(code, Code());
        string id;
        using (var scope = ScopedService.CreateScope())
        {
            using var host = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("");
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = await uow.Request(new CreateUserRequest
            {
                Username = Code(), Password = "Password123!".ToMd5(), OrgCodes = [code], RoleIds = [a.RoleId]
            });
            user.TenantCode.ShouldBe("");
            id = user.Id;
            await uow.SaveChanges();
        }
        using var client = SuperAdminClient;
        await client.PostGqlRequest("mutation($request: ChangeOrganizationMembersRequest!) { changeOrganizationMembers(request: $request) }",
            new { request = new { userIds = new[] { a.Id, id }, orgCode = a.ExtraCode, add = true } });
        Verify(a, code, code + ".leaf", a.ExtraCode);
        Verify(a with { Id = id }, code, a.ExtraCode);
        Verify(b, code, code + ".leaf");
    }

    [Theory]
    [InlineData("editUser")]
    [InlineData("assignOrgs")]
    public async Task CanResubmitLocalCodeSharedByOtherTenants(string action)
    {
        var code = Code();
        var a = await Seed(code, Code());
        var b = await Seed(code, Code());
        using var client = SuperAdminClient;
        if (action == "editUser")
            await client.PostGqlRequest("mutation($request: EditUserRequest!) { editUser(request: $request) { id } }",
                new { request = new { id = a.Id, orgCodes = new[] { code }, roleIds = new[] { a.RoleId } } });
        else
            await client.PostGqlRequest("mutation($request: AssignOrgRequest!) { assignOrgs(request: $request) }",
                new { request = new { userOrgsMap = new[] { new { userId = a.Id, orgCodes = new[] { code } } } } });
        Verify(a, code);
        Verify(b, code, code + ".leaf");
    }

    [Theory]
    [InlineData("editOrg")]
    [InlineData("editRole")]
    [InlineData("assignOrgs")]
    [InlineData("assignRoles")]
    [InlineData("addMember")]
    [InlineData("mixedTenants")]
    public async Task RejectsForeignReferencesBeforeChangingMembers(string action)
    {
        var code = Code();
        var a = await Seed(code, Code());
        var b = await Seed(code, Code());
        var foreignCodes = new[] { b.ExtraCode };
        var foreignRoles = new[] { b.RoleId };
        (string operation, object request) = action switch
        {
            "editOrg" => ("editUser(request: $request) { id }", (object)new { id = a.Id, orgCodes = foreignCodes }),
            "editRole" => ("editUser(request: $request) { id }", new { id = a.Id, roleIds = foreignRoles }),
            "assignOrgs" => ("assignOrgs(request: $request)", new { userOrgsMap = new[] { new { userId = a.Id, orgCodes = foreignCodes } } }),
            "assignRoles" => ("assignRoles(request: $request)", new { userIds = new[] { a.Id }, roles = foreignRoles }),
            "addMember" => ("changeOrganizationMembers(request: $request)", new { userIds = new[] { a.Id }, orgCode = b.ExtraCode, add = true }),
            _ => ("changeOrganizationMembers(request: $request)", new { userIds = new[] { a.Id, b.Id }, orgCode = code, add = false })
        };
        var inputType = action switch
        {
            "editOrg" or "editRole" => "EditUserRequest",
            "assignOrgs" => "AssignOrgRequest",
            "assignRoles" => "AssignRoleRequest",
            _ => "ChangeOrganizationMembersRequest"
        };
        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest($"mutation($request: {inputType}!) {{ {operation} }}",
            new { request }, ignoreError: true);
        ((string)response["errors"]![0]!["extensions"]!["code"]!).ShouldBe("VALIDATION_ERROR");
        Verify(a, code, code + ".leaf");
        Verify(b, code, code + ".leaf");
    }

    [Fact]
    public async Task DuplicateLocalCodeCannotMaskAMissingCode()
    {
        var code = Code();
        var a = await Seed(code, null);
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.Attach(new Org(a.ExtraCode, "重复编码"));
            await uow.SaveChanges();
        }
        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest("mutation($request: EditUserRequest!) { editUser(request: $request) { id } }",
            new { request = new { id = a.Id, orgCodes = new[] { a.ExtraCode, Code() } } }, ignoreError: true);
        ((string)response["errors"]![0]!["extensions"]!["code"]!).ShouldBe("VALIDATION_ERROR");
        Verify(a, code, code + ".leaf");
    }

    [Fact]
    public async Task HostOrganizationImportLeavesTenantOrganizationIntact()
    {
        var code = Code();
        var a = await Seed(code, Code());
        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest("mutation($request: ImportOrgRequest!) { importOrg(request: $request) { id } }",
            new { request = new { orgItems = new[] { new { code, name = "宿主总部" } } } });
        ((string)response["data"]!["importOrg"]![0]!["id"]!).ShouldNotBe(a.RootId);
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        uow.Query<IOrg>().Single(o => o.Id == a.RootId).Name.ShouldBe("总部");
    }

    [Fact]
    public async Task HostUserCreationRejectsForeignRolesAndOrganizations()
    {
        var a = await Seed(Code(), Code());
        using var client = SuperAdminClient;
        var username = Code();
        var (response, _) = await client.PostGqlRequest("mutation($request: CreateUserRequest!) { createUser(request: $request) { id } }",
            new { request = new { username, password = "Password123!".ToMd5(), orgCodes = new[] { a.ExtraCode }, roleIds = new[] { a.RoleId } } }, ignoreError: true);
        ((string)response["errors"]![0]!["extensions"]!["code"]!).ShouldBe("VALIDATION_ERROR");
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        uow.Query<IUser>().Any(u => u.Username == username).ShouldBeFalse();
    }

    [Fact]
    public async Task NewChildAddsOnlyMembersOfTheCurrentTenantParent()
    {
        var code = Code();
        var a = await Seed(code, null);
        var b = await Seed(code, Code());
        using var client = SuperAdminClient;
        await client.PostGqlRequest("mutation($request: CreateOrgRequest!) { createOrg(request: $request) { id } }",
            new { request = new { code = code + ".other", name = "新分部" } });
        Verify(a, code, code + ".leaf", code + ".other");
        Verify(b, code, code + ".leaf");
    }

    [Fact]
    public async Task RenameCascadesToOnlyTheSelectedTenant()
    {
        var code = Code();
        var next = Code();
        var a = await Seed(code, Code());
        var b = await Seed(code, Code());
        using var client = SuperAdminClient;
        await client.PostGqlRequest("mutation($request: UpdateOrgRequest!) { updateOrg(request: $request) { id } }",
            new { request = new { id = a.RootId, code = next } });
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        uow.Query<IOrg>().Single(o => o.Id == a.ChildId).Code.ShouldBe(next + ".leaf");
        uow.Query<IOrg>().Single(o => o.Id == b.ChildId).Code.ShouldBe(code + ".leaf");
        Verify(a, next, next + ".leaf");
        Verify(b, code, code + ".leaf");
    }

    [Fact]
    public async Task HostUserHistoryIncludesChangesWithoutTenantField()
    {
        var member = await Seed(Code(), "");
        using var client = SuperAdminClient;
        var (edited, _) = await client.PostGqlRequest("""
            mutation($id: String!) { editUser(request: { id: $id, isEnable: false }) { id isEnable } }
            """, new { id = member.Id });
        edited["errors"].ShouldBeNull();
        edited["data"]!["editUser"]!["isEnable"]!.GetValue<bool>().ShouldBeFalse();
        using (var scope = RootService.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
            var changed = await db.Collection<UserChangeRecord>().UpdateOneAsync(x => x.UserId == member.Id,
                Builders<UserChangeRecord>.Update.Unset(x => x.TenantCode));
            changed.ModifiedCount.ShouldBe(1);
        }

        var (response, _) = await client.PostGqlRequest("""
            query($id: String!) {
                userChangeRecords(userId: $id) { totalCount items { userId changes { key } } }
            }
            """, new { id = member.Id });
        response["errors"].ShouldBeNull();
        var history = response["data"]!["userChangeRecords"]!;
        await TestExtensions.WriteBusinessEvidence(nameof(HostUserHistoryIncludesChangesWithoutTenantField),
            new { member.Id, history });
        history["totalCount"]!.GetValue<int>().ShouldBe(1);
        var item = history["items"]!.AsArray().Single()!;
        item["userId"]!.GetValue<string>().ShouldBe(member.Id);
        item["changes"]!.AsArray().Single()!["key"]!.GetValue<string>().ShouldBe("isEnable");
    }

    [Fact]
    public async Task LegacyHostRoleCodeCannotBeCreatedTwice()
    {
        var roleCode = Code();
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = work.Attach(new Role(roleCode));
            await work.SaveChanges();
            var changed = await work.DbContext.Collection<Role>().UpdateOneAsync(x => x.Id == role.Id,
                Builders<Role>.Update.Unset(x => x.TenantCode));
            changed.ModifiedCount.ShouldBe(1);
        }

        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest("""
            mutation($roleCode: String!) { createRole(request: { roleCode: $roleCode, roleName: "Duplicate" }) { id } }
            """, new { roleCode }, ignoreError: true);
        using var read = RootService.CreateScope();
        var names = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>()
            .Where(x => x.Code == roleCode).Select(x => x.Name).ToList();
        var error = response["errors"]?[0];
        await TestExtensions.WriteBusinessEvidence(nameof(LegacyHostRoleCodeCannotBeCreatedTwice),
            new { roleCode, names, code = error?["extensions"]?["code"] });
        names.ShouldBe([roleCode]);
        error!["extensions"]!["code"]!.GetValue<string>().ShouldBe("VALIDATION_ERROR");
        error["message"]!.GetValue<string>().ShouldContain("角色重复");
    }

    [Fact]
    public async Task SettingDefaultRoleChangesOnlyTheSelectedTenant()
    {
        async Task<string> CreateRole(string tenant, bool isDefault)
        {
            using var scope = RootService.CreateScope();
            using var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = await work.Request(new CreateRoleRequest { RoleCode = Code(), RoleName = Code(), IsDefault = isDefault });
            await work.SaveChanges();
            return role.Id;
        }

        var tenant = Code();
        var previous = await CreateRole(tenant, true);
        var selected = await CreateRole(tenant, false);
        var foreign = await CreateRole(Code(), true);
        using var admin = SuperAdminClient;
        var (response, _) = await admin.PostGqlRequest("""
            mutation($roleId: String!) { setRoleDefault(request: { roleId: $roleId }) }
            """, new { roleId = selected });
        response["errors"].ShouldBeNull();
        response["data"]!["setRoleDefault"]!.GetValue<bool>().ShouldBeTrue();

        using var read = RootService.CreateScope();
        var ids = new[] { previous, selected, foreign };
        var roles = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>()
            .Where(x => ids.Contains(x.Id)).ToList().ToDictionary(x => x.Id, x => x.IsDefault);
        await TestExtensions.WriteBusinessEvidence(nameof(SettingDefaultRoleChangesOnlyTheSelectedTenant),
            new { previous, selected, foreign, roles });
        roles[previous].ShouldBeFalse();
        roles[selected].ShouldBeTrue();
        roles[foreign].ShouldBeTrue();
    }
}
