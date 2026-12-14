using System.Text.Json.Nodes;
using Geex.Abstractions;
using Geex.Validation;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Entities;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class PartialUpdateApiTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static void ShouldRejectPatch(JsonNode response, string operation)
    {
        var error = response["errors"]!.AsArray().Single()!;
        error["path"]![0]!.GetValue<string>().ShouldBe(operation);
        error["extensions"]!["code"]!.GetValue<string>().ShouldBe(ValidateRule.ValidationErrorCode);
        error["message"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        (response["data"]?[operation]).ShouldBeNull();
    }

    [Fact]
    public void DirectOrgEditRejectsExplicitNullAndPreservesOmittedFields()
    {
        IOrg org = new Org("engineering", "Engineering");
        Should.Throw<BusinessException>(() => org.UpdateOrg(UpdateOrgRequest.New(org.Id, name: null)));
        org.Name.ShouldBe("Engineering");
        Should.Throw<BusinessException>(() => org.UpdateOrg(UpdateOrgRequest.New(org.Id, name: "Invalid", code: null)));
        Should.Throw<BusinessException>(() => org.UpdateOrg(UpdateOrgRequest.New(org.Id, orgType: null)));
        org.Name.ShouldBe("Engineering");
        org.UpdateOrg(UpdateOrgRequest.New(org.Id, name: "研发"));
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
        string id;
        string roleId;
        using (var setup = ScopedService.CreateScope())
        {
            var uow = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = await uow.Request(new CreateRoleRequest { RoleName = name, RoleCode = name });
            roleId = role.Id;
            await uow.Request(CreateOrgRequest.New(name, name, OrgTypeEnum.Default));
            await uow.SaveChanges();
            var user = await uow.Request(new CreateUserRequest
            {
                Username = name, Nickname = "Original", Email = $"{name}@test.com", IsEnable = true,
                Password = "Password123!", RoleIds = [roleId], OrgCodes = [name]
            });
            user.Claims = [new UserClaim("example", "preserve")];
            id = user.Id;
            await uow.SaveChanges();
        }

        var client = SuperAdminClient;
        var (updated, _) = await client.PostGqlRequest(EditUser, new { request = new { id, nickname = "Changed" } });
        updated["errors"].ShouldBeNull();
        updated["data"]!["editUser"]!["id"]!.GetValue<string>().ShouldBe(id);
        updated["data"]!["editUser"]!["nickname"]!.GetValue<string>().ShouldBe("Changed");
        using (var read = ScopedService.CreateScope())
        {
            var user = await read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().OneAsync(id);
            user.Nickname.ShouldBe("Changed");
            user.Email.ShouldBe($"{name}@test.com");
            user.Claims.Single().ClaimValue.ShouldBe("preserve");
            user.RoleIds.ShouldBe([roleId]);
            user.OrgCodes.ShouldBe([name]);
        }

        foreach (var field in new[] { "roleIds", "orgCodes", "claims", "isEnable", "username" })
        {
            var request = new Dictionary<string, object?> { ["id"] = id, ["nickname"] = "Must not persist", [field] = null };
            var (rejected, _) = await client.PostGqlRequest(EditUser, new { request }, ignoreError: true);
            ShouldRejectPatch(rejected, "editUser");
        }
        var (cleared, _) = await client.PostGqlRequest(EditUser, new
        {
            request = new { id, email = (string?)null, isEnable = false, roleIds = Array.Empty<string>(),
                orgCodes = Array.Empty<string>(), claims = Array.Empty<object>() }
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
        await TestExtensions.WriteBusinessEvidence(nameof(UserPatchPreservesUnsubmittedClaimsAndClearsOnlyExplicitValues),
            new { id, saved.Nickname, saved.IsEnable, saved.Email, saved.RoleIds, saved.OrgCodes, claimCount = saved.Claims.Count });
    }

    [Fact]
    public async Task RoleOrgAndMessageRejectInvalidPatchesAndPersistSuppliedValues()
    {
        var name = $"p{ObjectId.GenerateNewId()}";
        string roleId, orgId, messageId;
        using (var setup = ScopedService.CreateScope())
        {
            var uow = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = await uow.Request(new CreateRoleRequest { RoleCode = name, RoleName = name, IsStatic = true });
            role.Description = "previous";
            roleId = role.Id;
            orgId = (await uow.Request(CreateOrgRequest.New(name, name, OrgTypeEnum.Default))).Id;
            var message = new Message(name, MessageSeverityType.Warn);
            uow.Attach(message);
            messageId = message.Id;
            await uow.SaveChanges();
        }

        var client = SuperAdminClient;
        foreach (var mutation in new[]
        {
            $$"""updateRole(request: { id: "{{roleId}}", name: "", isStatic: false }) { id }""",
            $$"""updateRole(request: { id: "{{roleId}}", isEnabled: null }) { id }""",
            $$"""updateOrg(request: { id: "{{orgId}}", code: null }) { id }""",
            $$"""editMessage(request: { id: "{{messageId}}", text: null })"""
        })
        {
            var (rejected, _) = await client.PostGqlRequest($"mutation {{ {mutation} }}", ignoreError: true);
            ShouldRejectPatch(rejected, mutation[..mutation.IndexOf('(')]);
        }

        var (updated, _) = await client.PostGqlRequest($$"""
            mutation {
              updateRole(request: { id: "{{roleId}}", description: null, isStatic: false }) { id }
              updateOrg(request: { id: "{{orgId}}", name: "Renamed" }) { id }
              editMessage(request: { id: "{{messageId}}", text: "Edited" })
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
        savedRole.IsStatic.ShouldBeFalse();
        var savedOrg = await read.Query<IOrg>().OneAsync(orgId);
        savedOrg.Name.ShouldBe("Renamed");
        savedOrg.Code.ShouldBe(name);
        var savedMessage = await read.Query<Message>().OneAsync(messageId);
        savedMessage.Title.ShouldBe("Edited");
        savedMessage.Severity.ShouldBe(MessageSeverityType.Warn);
        await TestExtensions.WriteBusinessEvidence(nameof(RoleOrgAndMessageRejectInvalidPatchesAndPersistSuppliedValues),
            new { roleId, orgId, messageId, savedRole.Description, savedRole.IsStatic, savedOrg.Name, savedMessage.Title });
    }
}
