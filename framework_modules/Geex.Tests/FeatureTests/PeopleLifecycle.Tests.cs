using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class PeopleLifecycleTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private const string Preview = """
        query($request: PreviewUserImportRequest!) {
            previewUserImport(request: $request) {
                errors { rowNumber message }
                references { organizations { id code } roles { id code } }
            }
        }
        """;
    private const string Import = """
        mutation($request: ImportUsersRequest!) {
            importUsers(request: $request) { createdCount errors { rowNumber message } }
        }
        """;
    private const string Edit = """
        mutation($request: EditUserRequest!) {
            editUser(request: $request) { id isEnable deactivationDate }
        }
        """;
    private const string History = """
        query($userId: String!) {
            userChangeRecords(userId: $userId, skip: 0, take: 10) {
                totalCount items { id occurredAt actorName source changes { key label before after } }
            }
        }
        """;

    private static string Code() => $"u{Guid.NewGuid():N}";

    private static UserImportRow Row(int row) => new()
    {
        RowNumber = row, Username = Code(), Password = $"Initial{row}!".ToMd5()
    };

    private static JsonNode Request(params UserImportRow[] rows)
        => JsonSerializer.SerializeToNode(new { rows }, JsonSerializerOptions.Web)!;

    [Theory]
    [InlineData("existing")]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("afterPreview")]
    public async Task ImportUsernameCannotUseAnotherRowsOrExistingPhone(string source)
    {
        var phone = $"139{Random.Shared.Next(10000000, 100000000)}";
        var claimant = Row(6) with { Username = phone };
        var other = Row(source == "before" ? 2 : 8) with { PhoneNumber = phone };
        var valid = Row(10);
        var rows = source switch
        {
            "before" => new[] { other, claimant, valid },
            "after" => [claimant, other, valid],
            _ => [claimant, valid]
        };
        async Task AddOwner()
        {
            using var create = RootService.CreateScope();
            var uow = create.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.Create(new CreateUserRequest { Username = other.Username, PhoneNumber = phone, Password = other.Password });
            await uow.SaveChanges();
        }

        if (source == "existing") await AddOwner();
        using var client = SuperAdminClient;
        var request = Request(rows);
        var (preview, _) = await client.PostGqlRequest(Preview, new { request });
        var initial = preview["data"]!["previewUserImport"]!["errors"]!.AsArray();
        if (source == "afterPreview") await AddOwner();
        var (result, _) = await client.PostGqlRequest(Import, new { request });
        var imported = result["data"]!["importUsers"]!;
        var final = imported["errors"]!.AsArray();
        using var verify = RootService.CreateScope();
        var users = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>();
        var names = rows.Select(x => x.Username).ToArray();
        var persisted = users.Count(x => names.Contains(x.Username));
        await TestExtensions.WriteBusinessEvidence(nameof(ImportUsernameCannotUseAnotherRowsOrExistingPhone),
            new { source, initial, final, persisted, created = (int)imported["createdCount"]! });
        if (source == "afterPreview") initial.ShouldBeEmpty();
        else JsonNode.DeepEquals(initial, final).ShouldBeTrue();
        ((int)imported["createdCount"]!).ShouldBe(0);
        persisted.ShouldBe(0);
        var error = final.Single()!;
        ((int)error["rowNumber"]!).ShouldBe(claimant.RowNumber);
        ((string)error["message"]!).ShouldContain("手机号");
    }

    [Fact]
    public async Task ImportRejectsReservedLoginIdentifierBeforeWritingAnyRows()
    {
        var valid = Row(2);
        var request = Request(valid, Row(7) with { Username = GeexConstants.SuperAdminId });
        using var client = SuperAdminClient;
        var (preview, _) = await client.PostGqlRequest(Preview, new { request });
        var (result, _) = await client.PostGqlRequest(Import, new { request });
        var errors = preview["data"]!["previewUserImport"]!["errors"]!.AsArray();
        var imported = result["data"]!["importUsers"]!;
        using var scope = RootService.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>();
        var persisted = users.Any(x => x.Username == valid.Username || x.Username == GeexConstants.SuperAdminId);
        await TestExtensions.WriteBusinessEvidence(nameof(ImportRejectsReservedLoginIdentifierBeforeWritingAnyRows),
            new { errors, imported, persisted });
        persisted.ShouldBeFalse();
        ((int)imported["createdCount"]!).ShouldBe(0);
        JsonNode.DeepEquals(errors, imported["errors"]).ShouldBeTrue();
        var error = errors.Single()!;
        ((int)error["rowNumber"]!).ShouldBe(7);
        ((string)error["message"]!).ShouldContain("保留");
    }

    [Fact]
    public async Task ImportAllowsUsingOwnPhoneAsUsername()
    {
        var phone = $"139{Random.Shared.Next(10000000, 100000000)}";
        var row = Row(4) with { Username = phone, PhoneNumber = phone };
        var request = Request(row);
        using var client = SuperAdminClient;
        var (preview, _) = await client.PostGqlRequest(Preview, new { request });
        preview["data"]!["previewUserImport"]!["errors"]!.AsArray().ShouldBeEmpty();
        var (result, _) = await client.PostGqlRequest(Import, new { request });
        ((int)result["data"]!["importUsers"]!["createdCount"]!).ShouldBe(1);
        using var verify = RootService.CreateScope();
        var saved = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().Single(x => x.Username == phone);
        saved.PhoneNumber.ShouldBe(phone);
    }

    [Fact]
    public async Task ImportedUserWithObjectIdShapedNameCanLoginByUsernameAndById()
    {
        var row = Row(2) with { Username = Guid.NewGuid().ToString("N")[..24] };
        using var client = SuperAdminClient;
        var (result, response) = await client.PostGqlRequest(Import, new { request = Request(row) });
        var imported = result["data"]!["importUsers"]!;
        imported["errors"]!.AsArray().ShouldBeEmpty(response);
        ((int)imported["createdCount"]!).ShouldBe(1);

        using var read = ScopedService.CreateScope();
        var users = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>();
        var id = users.Single(x => x.Username == row.Username).Id;
        foreach (var identifier in new[] { row.Username, id })
        {
            using var login = ScopedService.CreateScope();
            var uow = login.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var session = await uow.Request(new AuthenticateRequest { UserIdentifier = identifier, Password = row.Password });
            session.UserId.ShouldBe(id);
            (users.MatchUserIdentifier(identifier)?.Id).ShouldBe(id);
            await uow.SaveChanges();
        }
    }

    private async Task<(string userId, string source, string other, string target)> CreateMember()
    {
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var source = Code();
        var other = Code();
        var target = Code();
        var sourceOrg = uow.Attach(new Org(source, source));
        var otherOrg = uow.Attach(new Org(other, other));
        uow.Attach(new Org(target, target));
        await uow.SaveChanges();
        var user = uow.Create(new CreateUserRequest
        {
            Username = Code(), Password = "Password123!".ToMd5(), Organizations = [new(sourceOrg.Id, source), new(otherOrg.Id, other)]
        });
        await uow.SaveChanges();
        return (user.Id, source, other, target);
    }

    private static JsonObject TransferConfirmation(object request, JsonNode preview)
    {
        var confirmation = JsonSerializer.SerializeToNode(request)!.AsObject();
        confirmation.Remove("userIds");
        confirmation["members"] = JsonSerializer.SerializeToNode(preview["data"]!["previewOrganizationMemberTransfer"]!
            .AsArray().Select(x => new { id = (string)x!["userId"]!, revision = (string)x["revision"]! }));
        return confirmation;
    }

    private object TransferRequest(string user, string source, string target)
    {
        using var scope = RootService.CreateScope();
        var orgs = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Org>();
        return new
        {
            sourceOrgCode = source, targetOrgCode = target, userIds = new[] { user },
            sourceOrgId = orgs.Single(x => x.Code == source && string.IsNullOrEmpty(x.TenantCode)).Id,
            targetOrgId = orgs.Single(x => x.Code == target && string.IsNullOrEmpty(x.TenantCode)).Id
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransferringMembersRejectsChangesToEitherMembershipAfterPreview(bool removeSource)
    {
        var (user, source, target, _) = await CreateMember();
        var request = JsonSerializer.SerializeToNode(TransferRequest(user, source, target))!;
        using var setup = RootService.CreateScope();
        var uow = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var peer = uow.Create(new CreateUserRequest
        {
            Username = Code(), Password = "Password123!".ToMd5(),
            Organizations = [new((string)request["sourceOrgId"]!, source)]
        });
        await uow.SaveChanges();
        request["userIds"] = new JsonArray(peer.Id, user);
        using var client = SuperAdminClient;
        var (before, _) = await client.PostGqlRequest(History, new { userId = peer.Id });
        var (preview, _) = await client.PostGqlRequest("""
            query($request: PreviewOrganizationMemberTransferRequest!) {
              previewOrganizationMemberTransfer(request: $request) { revision userId before after }
            }
            """, new { request });
        var rows = preview["data"]!["previewOrganizationMemberTransfer"]!.AsArray();
        Assert.Equal(2, rows.Count);
        var selected = Assert.Single(rows, x => (string?)x!["userId"] == user)!;
        Assert.Equal(2, selected["before"]!.AsArray().Count);
        Assert.Equal(target, (string?)Assert.Single(selected["after"]!.AsArray()));
        var remaining = removeSource ? target : source;
        using var edit = RootService.CreateScope();
        var work = edit.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Query<User>().Single(x => x.Id == user).AssignOrgs([remaining]);
        await work.SaveChanges();

        var (result, _) = await client.PostGqlRequest("""
            mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }
            """, new { request = TransferConfirmation(request, preview) }, ignoreError: true);
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Id == user);
        Assert.Equal([remaining], saved.OrgCodes);
        Assert.Equal([source], check.ServiceProvider.GetRequiredService<IUnitOfWork>()
            .Query<User>().Single(x => x.Id == peer.Id).OrgCodes);
        var (after, _) = await client.PostGqlRequest(History, new { userId = peer.Id });
        Assert.True(JsonNode.DeepEquals(before["data"], after["data"]));
        Assert.Equal("Conflict", (string?)result["errors"]![0]!["extensions"]!["code"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransferRejectsAReusedCodeAfterPreview(bool replaceSource)
    {
        var (user, source, other, target) = await CreateMember();
        var request = TransferRequest(user, source, target);
        using var client = SuperAdminClient;
        var (preview, _) = await client.PostGqlRequest("""
            query($request: PreviewOrganizationMemberTransferRequest!) {
                previewOrganizationMemberTransfer(request: $request) { revision userId after }
            }
            """, new { request });
        preview["errors"].ShouldBeNull();
        using var writer = RootService.CreateScope();
        var uow = writer.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var reusedCode = replaceSource ? source : target;
        var newCode = Code();
        uow.Query<Org>().Single(x => x.Code == reusedCode).SetCode(newCode);
        await uow.SaveChanges();
        uow.Attach(new Org(reusedCode, "Replacement"));
        await uow.SaveChanges();
        var (result, _) = await client.PostGqlRequest("""
            mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }
            """, new { request = TransferConfirmation(request, preview) }, ignoreError: true);
        result["errors"]![0]!["extensions"]!["code"]!.GetValue<string>().ShouldBe("Conflict");
        using var check = RootService.CreateScope();
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Id == user)
            .OrgCodes.ShouldBe([replaceSource ? newCode : source, other]);
    }

    [Fact]
    public async Task ReusedOrgCodesInAnotherTenantDoNotAffectMemberSelectionOrChangeHistory()
    {
        var (userId, source, other, target) = await CreateMember();
        var foreignCode = Code();
        var tenant = Code();
        using (var scope = ScopedService.CreateScope())
        {
            using var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var foreign = uow.Attach(new Org(source, "另一租户的来源组织"));
            uow.Attach(new Org(foreignCode, "另一租户的目标组织"));
            uow.Attach(new Role(foreignCode));
            await uow.SaveChanges();
            uow.Create(new CreateUserRequest
            {
                Username = Code(), Password = "Password123!".ToMd5(), Organizations = [new(foreign.Id, source)]
            });
            await uow.SaveChanges();
        }
        using var client = SuperAdminClient;
        const string membersQuery = """
            query($source: String!, $tenant: String!) {
                users(filter: { orgCodes: { some: { eq: $source } }, tenantCode: { eq: $tenant } }) {
                    totalCount items { id tenantCode }
                }
            }
            """;
        var (outside, _) = await client.PostGqlRequest(membersQuery, new { source, tenant });
        // pims 宿主放行全部：GQL 显式 tenantCode 过滤后宿主同样可见（V11 宿主仅宿主记录时为 0）。
        ((int)outside["data"]!["users"]!["totalCount"]!).ShouldBe(1);
        using var selected = SuperAdminClient;
        selected.DefaultRequestHeaders.Add("__tenant", tenant);
        var (members, _) = await selected.PostGqlRequest(membersQuery, new { source, tenant });
        ((int)members["data"]!["users"]!["totalCount"]!).ShouldBe(1);
        ((string)members["data"]!["users"]!["items"]![0]!["tenantCode"]!).ShouldBe(tenant);
        var import = Request(Row(2) with { OrgCodes = [foreignCode], RoleCodes = [foreignCode] });
        var (preview, _) = await client.PostGqlRequest(Preview, new { request = import });
        preview["data"]!["previewUserImport"]!["errors"]!.AsArray().Count.ShouldBe(2);
        const string transfer = """
            mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }
            """;
        var input = TransferRequest(userId, source, target);
        var (snapshot, _) = await client.PostGqlRequest("""
            query($request: PreviewOrganizationMemberTransferRequest!) {
              previewOrganizationMemberTransfer(request: $request) { revision userId }
            }
            """, new { request = input });
        var (result, _) = await client.PostGqlRequest(transfer, new { request = TransferConfirmation(input, snapshot) });
        ((bool)result["data"]!["transferOrganizationMembers"]!).ShouldBeTrue();
        var (_, history) = await client.PostGqlRequest(History, new { userId });
        history.ShouldContain(source);
        history.ShouldNotContain("另一租户的来源组织");
    }

    [Fact]
    public async Task ImportMissingUsernameAndPasswordAreRowErrors()
    {
        using var client = SuperAdminClient;
        var request = new { rows = new[] { new { rowNumber = 3, username = (string?)null, password = (string?)null,
            orgCodes = (string[]?)null, roleCodes = (string[]?)null } } };
        var (preview, _) = await client.PostGqlRequest(Preview, new { request });
        preview["data"]!["previewUserImport"]!["errors"]!.AsArray().Count.ShouldBe(2);
    }

    [Fact]
    public async Task UnprivilegedUserCannotImportOrInspectHandoverOrTransferMembers()
    {
        var (userId, source, _, target) = await CreateMember();
        using var client = UserClient(userId);
        async Task Denied(string query, object variables)
        {
            var (response, _) = await client.PostGqlRequest(query, variables, ignoreError: true);
            ((string)response["errors"]![0]!["extensions"]!["code"]!).ShouldBe("AUTH_NOT_AUTHORIZED");
        }
        var row = Row(2);
        await Denied(Preview, new { request = Request(row) });
        await Denied(Import, new { request = Request(row) });
        await Denied("query($userId: String!) { userHandoverItems(userId: $userId) { label count } }", new { userId });
        await Denied(History, new { userId });
        var request = TransferRequest(userId, source, target);
        await Denied("query($request: PreviewOrganizationMemberTransferRequest!) { previewOrganizationMemberTransfer(request: $request) { revision userId } }", new { request });
        var confirmation = JsonSerializer.SerializeToNode(request)!.AsObject();
        confirmation.Remove("userIds");
        confirmation["members"] = JsonSerializer.SerializeToNode(new[] { new { id = userId, revision = "old" } });
        await Denied("mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }", new { request = confirmation });
        using var read = ScopedService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>().Any(x => x.Username == row.Username).ShouldBeFalse();
    }

    [Fact]
    public async Task InvalidRowsIncludeSheetNumbersAndPreventAllWrites()
    {
        var valid = Row(2);
        var duplicate = Row(4) with { OrgCodes = [Code()], RoleCodes = [Code()], Password = "" };
        var badContact = Row(9) with { PhoneNumber = "abc", Username = duplicate.Username };
        var request = Request(valid, duplicate, badContact);
        using var client = SuperAdminClient;
        var (preview, _) = await client.PostGqlRequest(Preview, new { request });
        var errors = preview["data"]!["previewUserImport"]!["errors"]!.AsArray();
        errors.Select(x => (int)x!["rowNumber"]!).Distinct().ShouldBe([4, 9]);
        foreach (var text in new[] { "初始密码", "组织编码", "角色编码", "用户名重复", "手机号" })
            errors.Any(x => ((string)x!["message"]!).Contains(text)).ShouldBeTrue();
        var (result, _) = await client.PostGqlRequest(Import, new { request });
        ((int)result["data"]!["importUsers"]!["createdCount"]!).ShouldBe(0);
        JsonNode.DeepEquals(result["data"]!["importUsers"]!["errors"]!, errors).ShouldBeTrue();
        using var scope = ScopedService.CreateScope();
        scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>()
            .Any(x => x.Username == valid.Username || x.Username == duplicate.Username).ShouldBeFalse();
    }

    [Fact]
    public async Task PreviewDoesNotWriteAndSubmitRechecksConflictsBeforeCreatingUsers()
    {
        var first = Row(2);
        var second = Row(3);
        var request = Request(first, second);
        using var client = SuperAdminClient;
        var (preview, _) = await client.PostGqlRequest(Preview, new { request });
        preview["data"]!["previewUserImport"]!["errors"]!.AsArray().ShouldBeEmpty();
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.Query<User>().Any(x => x.Username == first.Username || x.Username == second.Username).ShouldBeFalse();
            uow.Create(new CreateUserRequest { Username = second.Username, Password = second.Password });
            await uow.SaveChanges();
        }
        var (result, _) = await client.PostGqlRequest(Import, new { request });
        ((int)result["data"]!["importUsers"]!["createdCount"]!).ShouldBe(0);
        ((int)result["data"]!["importUsers"]!["errors"]![0]!["rowNumber"]!).ShouldBe(3);
        using var read = ScopedService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Any(x => x.Username == first.Username).ShouldBeFalse();
    }

    [Fact]
    public async Task TransactionFailureRollsBackEveryImportedRow()
    {
        var rows = new List<UserImportRow> { Row(2), Row(3) };
        string winnerId;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new ImportUsersRequest { Rows = rows });
            result.CreatedCount.ShouldBe(2);
            using var winner = RootService.CreateScope();
            var other = winner.ServiceProvider.GetRequiredService<IUnitOfWork>();
            winnerId = other.Create(new CreateUserRequest { Username = rows[1].Username, Password = rows[1].Password }).Id;
            await other.SaveChanges();

            var failure = await Should.ThrowAsync<MongoException>(() => uow.SaveChanges());
            if (failure is MongoCommandException command)
                command.Code.ShouldBe(112);
            else
                failure.ShouldBeOfType<MongoWriteException>().WriteError.Category.ShouldBe(ServerErrorCategory.DuplicateKey);
            uow.DbContext.Session.IsInTransaction.ShouldBeFalse();
        }
        using var read = ScopedService.CreateScope();
        var names = rows.Select(x => x.Username).ToList();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Where(x => names.Contains(x.Username));
        saved.Single().Id.ShouldBe(winnerId);
    }

    [Fact]
    public async Task Import_after_a_code_was_reassigned_must_not_silently_switch_the_reviewed_organization()
    {
        var code = Code();
        var row = Row(3) with { OrgCodes = [code] };
        var request = Request(Row(2), row);
        using var client = SuperAdminClient;
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var original = work.Attach(new Org(code, "原组织"));
            await work.SaveChanges();
            var (preview, _) = await client.PostGqlRequest(Preview, new { request });
            preview["data"]!["previewUserImport"]!["errors"]!.AsArray().ShouldBeEmpty();
            request["references"] = preview["data"]!["previewUserImport"]!["references"]!.DeepClone();
            ((string)request["references"]!["organizations"]![0]!["id"]!).ShouldBe(original.Id);
            original.SetCode(Code());
            await work.SaveChanges();
            work.Attach(new Org(code, "替代组织"));
            await work.SaveChanges();
        }
        var (result, _) = await client.PostGqlRequest(Import, new { request });
        var imported = result["data"]!["importUsers"]!;
        ((int)imported["createdCount"]!).ShouldBe(0);
        imported["errors"]!.AsArray().Single()!["rowNumber"]!.GetValue<int>().ShouldBe(row.RowNumber);
        using var check = RootService.CreateScope();
        var names = new[] { (string)request["rows"]![0]!["username"]!, row.Username };
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Any(x => names.Contains(x.Username)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("noPreview")]
    [InlineData("changedRole")]
    [InlineData("missingOrg")]
    public async Task Import_checks_the_identity_of_each_reference_before_creating_any_users(string scenario)
    {
        var code = Code();
        var first = Row(2);
        var second = Row(5) with { RoleCodes = [code], OrgCodes = [code] };
        var third = Row(9) with { RoleCodes = [code] };
        var request = Request(first, second, third);
        using var client = SuperAdminClient;
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var role = work.Attach(new Role(code));
            work.Attach(new Org(code, code));
            await work.SaveChanges();
            if (scenario != "noPreview")
            {
                var (preview, _) = await client.PostGqlRequest(Preview, new { request });
                var references = preview["data"]!["previewUserImport"]!["references"]!.DeepClone();
                ((string)references["roles"]![0]!["id"]!).ShouldBe(role.Id);
                request["references"] = references;
                if (scenario == "missingOrg") references["organizations"]!.AsArray().Clear();
                else
                {
                    await role.DeleteAsync();
                    await work.SaveChanges();
                    work.Attach(new Role(code));
                    await work.SaveChanges();
                }
            }
        }

        var (result, _) = await client.PostGqlRequest(Import, new { request });
        var imported = result["data"]!["importUsers"]!;
        ((int)imported["createdCount"]!).ShouldBe(0);
        var errors = imported["errors"]!.AsArray();
        errors.Select(error => (int)error!["rowNumber"]!).Order().ToArray().ShouldBe(scenario switch
        {
            "noPreview" => [5, 5, 9], "changedRole" => [5, 9], _ => [5]
        });
        errors.ShouldAllBe(error => ((string)error!["message"]!).Contains("预检"));
        using var check = RootService.CreateScope();
        var names = new[] { first.Username, second.Username, third.Username };
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Any(x => names.Contains(x.Username)).ShouldBeFalse();
    }

    [Fact]
    public async Task ImportResolvesExistingOrganizationAndRoleAndHashesEachPassword()
    {
        var org = Code();
        var role = new Role(Code());
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.Attach(new Org(org, org));
            uow.Attach(role);
            await uow.SaveChanges();
        }
        var rows = new[] { Row(2) with { OrgCodes = [org], RoleCodes = [role.Code] }, Row(7) };
        using var client = SuperAdminClient;
        var request = Request(rows);
        var (preview, _) = await client.PostGqlRequest(Preview, new { request });
        request["references"] = preview["data"]!["previewUserImport"]!["references"]!.DeepClone();
        var (result, response) = await client.PostGqlRequest(Import, new { request });
        var imported = result["data"]!["importUsers"]!;
        imported["errors"]!.AsArray().ShouldBeEmpty(response);
        ((int)imported["createdCount"]!).ShouldBe(2);
        using var read = ScopedService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>();
        foreach (var row in rows)
        {
            response.ShouldNotContain(row.Password);
            var user = saved.Single(x => x.Username == row.Username);
            user.OrgCodes.ShouldBe(row.OrgCodes);
            user.RoleIds.ShouldBe(row.RoleCodes.Count > 0 ? [role.Id] : new List<string>());
            user.CheckPassword(row.Password).ShouldBeTrue();
            user.CheckPassword(rows.Single(x => x != row).Password).ShouldBeFalse();
        }
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("replace")]
    [InlineData("missingId")]
    public async Task TransferChecksTheSameOrganizationSnapshotForPreviewAndCommit(string change)
    {
        var (user, source, other, target) = await CreateMember();
        var request = JsonSerializer.SerializeToNode(TransferRequest(user, source, target))!;
        using var client = SuperAdminClient;
        const string preview = "query($request: PreviewOrganizationMemberTransferRequest!) { previewOrganizationMemberTransfer(request: $request) { revision userId } }";
        const string transfer = "mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }";
        var (snapshot, _) = await client.PostGqlRequest(preview, new { request });
        using var writer = RootService.CreateScope();
        var work = writer.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var destination = work.Query<Org>().Single(x => x.Code == target);
        if (change == "missingId") request["targetOrgId"] = "";
        else if (change == "delete") await destination.DeleteAsync();
        else destination.SetCode(Code());
        await work.SaveChanges();
        if (change == "replace")
        {
            work.Attach(new Org(target, target));
            await work.SaveChanges();
        }
        foreach (var query in new[] { preview, transfer })
        {
            using var result = await client.PostAsJsonAsync(GqlEndpoint, new
            {
                query,
                variables = new { request = query == preview ? request : TransferConfirmation(request, snapshot) }
            });
            var body = await result.Content.ReadFromJsonAsync<JsonNode>();
            var error = body!["errors"]![0]!["extensions"]!;
            if (change == "missingId") ((string?)error["code"]).ShouldBe("VALIDATION_ERROR");
            else
            {
                result.StatusCode.ShouldBe(HttpStatusCode.Conflict);
                ((string?)error["reason"]).ShouldBe("SelectionChanged");
            }
            using var read = RootService.CreateScope();
            read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Id == user)
                .OrgCodes.ShouldBe([source, other]);
        }
    }

    [Fact]
    public async Task TransferPreviewAndCommitOnlyReplaceSourceAndRejectStaleSelection()
    {
        var (userId, source, other, target) = await CreateMember();
        var request = TransferRequest(userId, source, target);
        using var client = SuperAdminClient;
        const string previewQuery = """
            query($request: PreviewOrganizationMemberTransferRequest!) {
                previewOrganizationMemberTransfer(request: $request) { revision userId username before after }
            }
            """;
        const string transfer = """
            mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }
            """;
        var (preview, _) = await client.PostGqlRequest(previewQuery, new { request });
        var row = preview["data"]!["previewOrganizationMemberTransfer"]![0]!;
        row["before"]!.AsArray().Select(x => (string)x!).ShouldBe([source, other]);
        row["after"]!.AsArray().Select(x => (string)x!).ShouldBe([other, target]);
        var confirmation = TransferConfirmation(request, preview);
        var (result, _) = await client.PostGqlRequest(transfer, new { request = confirmation });
        ((bool)result["data"]!["transferOrganizationMembers"]!).ShouldBeTrue();
        var (stale, _) = await client.PostGqlRequest(transfer, new { request = confirmation }, ignoreError: true);
        stale["errors"]!.ShouldNotBeNull();
        using var scope = ScopedService.CreateScope();
        scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Id == userId)
            .OrgCodes.ShouldBe([other, target]);
        var (history, _) = await client.PostGqlRequest(History, new { userId });
        var records = history["data"]!["userChangeRecords"]!;
        ((int)records["totalCount"]!).ShouldBe(1);
        ((string)records["items"]![0]!["changes"]![0]!["key"]!).ShouldBe("orgCodes");
    }

    [Fact]
    public async Task ScheduleUsesShanghaiEndOfDayAndCancellationAndJobHaveHistory()
    {
        var (userId, _, _, _) = await CreateMember();
        using var client = SuperAdminClient;
        var (scheduled, _) = await client.PostGqlRequest(Edit, new { request = new { id = userId, revision = await client.ReadIdentityRevision("users", userId), deactivationDate = "2099-12-30" } });
        ((string)scheduled["data"]!["editUser"]!["deactivationDate"]!).ShouldBe("2099-12-30");
        using (var scope = ScopedService.CreateScope())
        {
            var user = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Id == userId);
            user.DeactivationAt.ShouldBe(new DateTimeOffset(2099, 12, 31, 0, 0, 0, TimeSpan.FromHours(8)));
        }
        var (cancelled, _) = await client.PostGqlRequest(Edit,
            new { request = new { id = userId, revision = await client.ReadIdentityRevision("users", userId), deactivationDate = (string?)null } });
        cancelled["data"]!["editUser"]!["deactivationDate"]!.ShouldBeNull();
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = uow.Query<User>().Single(x => x.Id == userId);
            user.DeactivationAt.ShouldBeNull();
            user.ScheduleDeactivation("2020-01-01", DateTimeOffset.UnixEpoch);
            await uow.SaveChanges();
        }
        using (var scope = ScopedService.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<UserDeactivationService>().DeactivateDueUser(userId, default)).ShouldBeTrue();
        using (var scope = ScopedService.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<UserDeactivationService>().DeactivateDueUser(userId, default)).ShouldBeFalse();
        var (history, _) = await client.PostGqlRequest(History, new { userId });
        var records = history["data"]!["userChangeRecords"]!;
        ((int)records["totalCount"]!).ShouldBe(3);
        ((string)records["items"]![0]!["source"]!).ShouldBe("定时取消激活");
        ((string)records["items"]![0]!["actorName"]!).ShouldBe("系统定时任务");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task OutstandingApprovalsAreAdvisoryAndRemainAssignedWhenDisabled(string? tenantCode)
    {
        var (userId, _, _, _) = await CreateMember();
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var initiator = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            _ = new ApprovalFlow(new CreateApprovalFlowRequest
            {
                Name = "交接检查", Nodes =
                [
                    new ApprovalFlowNodeData { Name = "当前节点", AuditUserId = userId, Index = 0 },
                    new ApprovalFlowNodeData { Name = "后续节点", AuditUserId = userId, Index = 1 }
                ]
            }, uow) { TenantCode = tenantCode };
            await uow.SaveChanges();
        }
        using var client = SuperAdminClient;
        const string checks = "query($userId: String!) { userHandoverItems(userId: $userId) { label count } }";
        var (preview, _) = await client.PostGqlRequest(checks, new { userId });
        ((string?)preview["data"]!["userHandoverItems"]![0]!["label"]).ShouldBe("pendingApprovals");
        ((int)preview["data"]!["userHandoverItems"]![0]!["count"]!).ShouldBe(1);
        var (edited, _) = await client.PostGqlRequest(Edit, new { request = new { id = userId, revision = await client.ReadIdentityRevision("users", userId), isEnable = false } });
        ((bool)edited["data"]!["editUser"]!["isEnable"]!).ShouldBeFalse();
        var (after, _) = await client.PostGqlRequest(checks, new { userId });
        JsonNode.DeepEquals(preview["data"]!, after["data"]!).ShouldBeTrue();
    }
}
