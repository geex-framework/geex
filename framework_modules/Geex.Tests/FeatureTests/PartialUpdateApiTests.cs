using System.Text.Json.Nodes;
using Geex.Validation;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Entities;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class PartialUpdateApiTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Theory]
    [InlineData("user")]
    [InlineData("role")]
    [InlineData("org")]
    public async Task IdentityEditRejectsChangesAfterOpeningTheForm(string kind)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var code = "review" + ObjectId.GenerateNewId();
        IRevisioned target = kind switch
        {
            "user" => work.Create(new CreateUserRequest { Username = code, Password = "Valid-123!", Email = code + "@initial.test" }),
            "role" => work.Create(new CreateRoleRequest { RoleCode = code, RoleName = "Initial" }),
            _ => work.Attach(new Org(code, "Initial"))
        };
        await work.SaveChanges();
        var id = target.Id;
        var operation = kind switch
        {
            "user" => "editUser(request: { id: $id, revision: $revision, email: $value })",
            "role" => "updateRole(request: { id: $id, revision: $revision, name: $value })",
            _ => "updateOrg(request: { id: $id, revision: $revision, name: $value })"
        };
        var mutation = "mutation($id: String!, $revision: String!, $value: String!) { " + operation + " { id } }";
        using var first = SuperAdminClient;
        using var second = SuperAdminClient;
        var revision = await first.ReadIdentityRevision(kind + "s", id);
        Assert.False(string.IsNullOrEmpty(revision));
        var winning = code + "@second.test";
        await second.PostGqlRequest(mutation, new { id, revision, value = winning });
        var (stale, _) = await first.PostGqlRequest(mutation, new { id, revision, value = code + "@first.test" }, ignoreError: true);
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var actual = kind switch
        {
            "user" => saved.Query<User>().Single(x => x.Id == id).Email,
            "role" => saved.Query<Role>().Single(x => x.Id == id).Name,
            _ => saved.Query<Org>().Single(x => x.Id == id).Name
        };
        Assert.Equal(winning, actual);
        Assert.Equal("RevisionChanged", (string?)stale["errors"]![0]!["extensions"]!["reason"]);
    }

    private static void ShouldRejectPatch(JsonNode response, string operation)
    {
        var error = response["errors"].ShouldNotBeNull().AsArray().Single()!;
        error["path"]![0]!.GetValue<string>().ShouldBe(operation);
        error["extensions"]!["code"]!.GetValue<string>().ShouldBe(ValidateRule.ValidationErrorCode);
        error["message"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        (response["data"]?[operation]).ShouldBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void RoleRejectsBlankIdentityBeforeChangingState(string? value)
    {
        Should.Throw<BusinessException>(() => new Role(value!));
        Should.Throw<BusinessException>(() => new Role("valid", value!));
        Should.Throw<BusinessException>(() => new Role(value!, "Valid"));
        var role = new Role("original", "Original");
        Should.Throw<BusinessException>(() => role.UpdateRole(new UpdateRoleRequest { Revision = role.Revision, Code = value, Name = "New" }));
        Should.Throw<BusinessException>(() => role.UpdateRole(new UpdateRoleRequest { Revision = role.Revision, Name = value, IsEnabled = false }));
        role.Code.ShouldBe("original");
        role.Name.ShouldBe("Original");
        role.IsEnabled.ShouldBeTrue();
    }

    [Theory]
    [InlineData("createRole", "roleName", " ")]
    [InlineData("createRole", "roleCode", "")]
    [InlineData("copyRole", "toRoleCode", "")]
    [InlineData("copyRole", "toRoleCode", "   ")]
    [InlineData("copyRole", "toRoleName", " ")]
    public async Task RoleWriteRejectsBlankIdentityWithoutPersisting(string operation, string field, string value)
    {
        var code = "role" + ObjectId.GenerateNewId();
        var target = code + "Target";
        var source = new JsonObject();
        using (var setup = RootService.CreateScope())
        {
            var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = work.Create(new CreateRoleRequest { RoleCode = code, RoleName = code });
            await work.SaveChanges();
            source["id"] = role.Id;
            source["revision"] = role.Revision;
        }
        var copy = operation == "copyRole";
        var request = copy
            ? new JsonObject { ["source"] = source, ["toRoleCode"] = target }
            : new JsonObject { ["roleCode"] = target, ["roleName"] = code };
        request[field] = value;
        var input = copy ? "CopyRoleRequest" : "CreateRoleRequest";
        var (response, _) = await SuperAdminClient.PostGqlRequest(
            $$"""mutation($request: {{input}}!) { {{operation}}(request: $request) { id } }""",
            new { request }, ignoreError: true);
        ShouldRejectPatch(response, operation);
        using var verify = RootService.CreateScope();
        var roles = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IRole>();
        roles.Any(x => x.Code == target || x.Code == "" || x.Code == "   " || x.Code == code + "_Copy").ShouldBeFalse();
    }

    [Fact]
    public async Task DirectOrgEditRejectsAnotherIdWithTheSameRevision()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var org = work.Attach(new Org("team" + ObjectId.GenerateNewId(), "原组织"));
        var other = work.Attach(new Org("team" + ObjectId.GenerateNewId(), "另一组织"));
        org.Revision.ShouldBe(other.Revision);
        var request = UpdateOrgRequest.New(other.Id, other.Revision, name: "错误改名");

        var failure = Record.Exception(() => org.UpdateOrg(request));
        await work.SaveChanges();

        using var verify = RootService.CreateScope();
        var stored = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>();
        stored.Single(x => x.Id == org.Id).Name.ShouldBe("原组织");
        Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(WriteConflictReason.SelectionChanged);
    }

    [Fact]
    public async Task DirectMessageEditRejectsAnotherIdWithTheSameRevision()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var message = work.Attach(new Message("原消息", MessageSeverityType.Info));
        var other = work.Attach(new Message("另一消息", MessageSeverityType.Info));
        message.Revision.ShouldBe(other.Revision);
        var request = new EditMessageRequest { Id = other.Id, Revision = other.Revision, Text = "错误改写" };

        var failure = Record.Exception(() => message.Edit(request));
        await work.SaveChanges();

        using var verify = RootService.CreateScope();
        var stored = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Message>();
        stored.Single(x => x.Id == message.Id).Title.ShouldBe("原消息");
        Assert.IsType<WriteConflictException>(failure).Reason.ShouldBe(WriteConflictReason.SelectionChanged);
    }

    [Fact]
    public void DirectOrgEditRejectsExplicitNullAndPreservesOmittedFields()
    {
        IOrg org = ScopedService.GetRequiredService<IUnitOfWork>().Attach(new Org("engineering", "Engineering"));
        Should.Throw<BusinessException>(() => org.UpdateOrg(UpdateOrgRequest.New(org.Id, org.Revision, name: null)));
        org.Name.ShouldBe("Engineering");
        Should.Throw<BusinessException>(() => org.UpdateOrg(UpdateOrgRequest.New(org.Id, org.Revision, name: "Invalid", code: null)));
        Should.Throw<BusinessException>(() => org.UpdateOrg(UpdateOrgRequest.New(org.Id, org.Revision, orgType: null)));
        org.Name.ShouldBe("Engineering");
        org.UpdateOrg(UpdateOrgRequest.New(org.Id, org.Revision, name: "研发"));
        org.Name.ShouldBe("研发");
        org.Code.ShouldBe("engineering");
        org.OrgType.ShouldBe(OrgTypeEnum.Default);
    }

    private const string EditUser = """
        mutation($request: EditUserRequest!) {
          editUser(request: $request) { id username nickname email isEnable roleIds orgCodes }
        }
        """;

    [Fact]
    public async Task UserPatchPreservesUnsubmittedClaimsAndClearsOnlyExplicitValues()
    {
        var name = $"patch_{ObjectId.GenerateNewId()}";
        string id, revision;
        string roleId;
        using (var setup = ScopedService.CreateScope())
        {
            var uow = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = uow.Create(new CreateRoleRequest { RoleName = name, RoleCode = name });
            roleId = role.Id;
            var org = await uow.Request(CreateOrgRequest.New(name, name, OrgTypeEnum.Default));
            await uow.SaveChanges();
            var user = uow.Create(new CreateUserRequest
            {
                Username = name, Nickname = "Original", Email = $"{name}@test.com", IsEnable = true,
                Password = "Password123!", RoleIds = [roleId], Organizations = [new(org.Id, name)]
            });
            user.Claims = [new UserClaim("example", "preserve")];
            id = user.Id;
            await uow.SaveChanges();
            revision = user.Revision;
        }

        var client = SuperAdminClient;
        var (updated, _) = await client.PostGqlRequest(EditUser, new { request = new { id, revision, nickname = "Changed" } });
        updated["errors"].ShouldBeNull();
        updated["data"]!["editUser"]!["id"]!.GetValue<string>().ShouldBe(id);
        updated["data"]!["editUser"]!["nickname"]!.GetValue<string>().ShouldBe("Changed");
        using (var read = ScopedService.CreateScope())
        {
            var user = await read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().OneAsync(id);
            revision = user.Revision;
            user.Nickname.ShouldBe("Changed");
            user.Email.ShouldBe($"{name}@test.com");
            user.Claims.Single().ClaimValue.ShouldBe("preserve");
            user.RoleIds.ShouldBe([roleId]);
            user.OrgCodes.ShouldBe([name]);
        }

        foreach (var field in new[] { "roleIds", "organizations", "orgCodes", "claims", "isEnable" })
        {
            var request = new Dictionary<string, object?> { ["id"] = id, ["revision"] = revision, ["nickname"] = "Must not persist", [field] = null };
            var (rejected, _) = await client.PostGqlRequest(EditUser, new { request }, ignoreError: true);
            ShouldRejectPatch(rejected, "editUser");
        }
        var (cleared, _) = await client.PostGqlRequest(EditUser, new
        {
            request = new { id, revision, email = (string?)null, isEnable = false, roleIds = Array.Empty<string>(),
                organizations = Array.Empty<object>(), claims = Array.Empty<object>() }
        });

        cleared["errors"].ShouldBeNull();
        var edited = cleared["data"]!["editUser"]!;
        edited["id"]!.GetValue<string>().ShouldBe(id);
        edited["isEnable"]!.GetValue<bool>().ShouldBeFalse();
        edited["email"].ShouldBeNull();
        edited["roleIds"]!.AsArray().ShouldBeEmpty();
        edited["orgCodes"]!.AsArray().ShouldBeEmpty();

        using var verify = ScopedService.CreateScope();
        var saved = await verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().OneAsync(id);
        saved.Nickname.ShouldBe("Changed");
        saved.Username.ShouldBe(name);
        saved.Email.ShouldBeNull();
        saved.IsEnable.ShouldBeFalse();
        saved.RoleIds.ShouldBeEmpty();
        saved.OrgCodes.ShouldBeEmpty();
        saved.Claims.ShouldBeEmpty();
        var (renamed, _) = await client.PostGqlRequest(EditUser, new
        {
            request = new { id, revision = saved.Revision, username = name + "_renamed" }
        }, ignoreError: true);
        ShouldRejectPatch(renamed, "editUser");
        (await verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().OneAsync(id)).Username.ShouldBe(name);
        await TestExtensions.WriteBusinessEvidence(nameof(UserPatchPreservesUnsubmittedClaimsAndClearsOnlyExplicitValues),
            new { id, saved.Nickname, saved.IsEnable, saved.Email, saved.RoleIds, saved.OrgCodes, claimCount = saved.Claims.Count });
    }

    [Fact]
    public async Task RoleOrgAndMessageRejectInvalidPatchesAndPersistSuppliedValues()
    {
        var name = $"p{ObjectId.GenerateNewId()}";
        string roleId, orgId, messageId, roleRevision, orgRevision, messageRevision;
        using (var setup = ScopedService.CreateScope())
        {
            var uow = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = uow.Create(new CreateRoleRequest { RoleCode = name, RoleName = name });
            role.Description = "previous";
            roleId = role.Id;
            var org = await uow.Request(CreateOrgRequest.New(name, name, OrgTypeEnum.Default));
            orgId = org.Id;
            var message = new Message(name, MessageSeverityType.Warn);
            uow.Attach(message);
            messageId = message.Id;
            await uow.SaveChanges();
            roleRevision = role.Revision;
            orgRevision = org.Revision;
            messageRevision = message.Revision;
        }

        var client = SuperAdminClient;
        foreach (var mutation in new[]
        {
            $$"""updateRole(request: { id: "{{roleId}}", revision: "{{roleRevision}}", name: "", isEnabled: false }) { id }""",
            $$"""updateRole(request: { id: "{{roleId}}", revision: "{{roleRevision}}", isEnabled: null }) { id }""",
            $$"""updateOrg(request: { id: "{{orgId}}", revision: "{{orgRevision}}", code: null }) { id }""",
            $$"""editMessage(request: { id: "{{messageId}}", revision: "{{messageRevision}}", text: null })"""
        })
        {
            var (rejected, _) = await client.PostGqlRequest($"mutation {{ {mutation} }}", ignoreError: true);
            ShouldRejectPatch(rejected, mutation[..mutation.IndexOf('(')]);
        }

        var (updated, _) = await client.PostGqlRequest($$"""
            mutation {
              updateRole(request: { id: "{{roleId}}", revision: "{{roleRevision}}", description: null, isEnabled: false }) { id }
              updateOrg(request: { id: "{{orgId}}", revision: "{{orgRevision}}", name: "Renamed" }) { id }
              editMessage(request: { id: "{{messageId}}", revision: "{{messageRevision}}", text: "Edited" })
            }
            """);

        updated["errors"].ShouldBeNull();
        updated["data"]!["updateRole"]!["id"]!.GetValue<string>().ShouldBe(roleId);
        updated["data"]!["updateOrg"]!["id"]!.GetValue<string>().ShouldBe(orgId);
        updated["data"]!["editMessage"]!.GetValue<bool>().ShouldBeTrue();

        using var verify = ScopedService.CreateScope();
        var read = verify.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var savedRole = await read.Query<IRole>().OneAsync(roleId);
        savedRole.Name.ShouldBe(name);
        savedRole.Description.ShouldBeNull();
        savedRole.IsEnabled.ShouldBeFalse();
        var savedOrg = await read.Query<IOrg>().OneAsync(orgId);
        savedOrg.Name.ShouldBe("Renamed");
        savedOrg.Code.ShouldBe(name);
        var savedMessage = await read.Query<Message>().OneAsync(messageId);
        savedMessage.Title.ShouldBe("Edited");
        savedMessage.Severity.ShouldBe(MessageSeverityType.Warn);
        await TestExtensions.WriteBusinessEvidence(nameof(RoleOrgAndMessageRejectInvalidPatchesAndPersistSuppliedValues),
            new { roleId, orgId, messageId, savedRole.Description, savedRole.IsEnabled, savedOrg.Name, savedMessage.Title });
    }
}
