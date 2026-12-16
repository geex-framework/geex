using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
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
}
