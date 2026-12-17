using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class PeopleLifecycleTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private const string Preview = """
        query($request: ImportUsersRequest!) {
            previewUserImport(request: $request) { errors { rowNumber message } }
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

    private async Task<(string userId, string source, string other, string target)> CreateMember()
    {
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var source = Code();
        var other = Code();
        var target = Code();
        foreach (var org in new[] { source, other, target }) uow.Attach(new Org(org, org));
        await uow.SaveChanges();
        var user = await uow.Request(new CreateUserRequest
        {
            Username = Code(), Password = "Password123!".ToMd5(), OrgCodes = [source, other]
        });
        await uow.SaveChanges();
        return (user.Id, source, other, target);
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
            uow.Attach(new Org(source, "另一租户的来源组织"));
            uow.Attach(new Org(foreignCode, "另一租户的目标组织"));
            uow.Attach(new Role(foreignCode));
            await uow.SaveChanges();
            await uow.Request(new CreateUserRequest
            {
                Username = Code(), Password = "Password123!".ToMd5(), OrgCodes = [source]
            });
            await uow.SaveChanges();
        }
        using var client = SuperAdminClient;
        var (members, _) = await client.PostGqlRequest("""
            query($source: String!, $tenant: String!) {
                users(filter: { orgCodes: { some: { eq: $source } }, tenantCode: { eq: $tenant } }) {
                    totalCount items { id tenantCode }
                }
            }
            """, new { source, tenant });
        ((int)members["data"]!["users"]!["totalCount"]!).ShouldBe(1);
        ((string)members["data"]!["users"]!["items"]![0]!["tenantCode"]!).ShouldBe(tenant);
        var import = Request(Row(2) with { OrgCodes = [foreignCode], RoleCodes = [foreignCode] });
        var (preview, _) = await client.PostGqlRequest(Preview, new { request = import });
        preview["data"]!["previewUserImport"]!["errors"]!.AsArray().Count.ShouldBe(2);
        const string transfer = """
            mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }
            """;
        var request = new { sourceOrgCode = source, targetOrgCode = target, userIds = new[] { userId } };
        var (result, _) = await client.PostGqlRequest(transfer, new { request });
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
        var request = new { sourceOrgCode = source, targetOrgCode = target, userIds = new[] { userId } };
        await Denied("query($request: TransferOrganizationMembersRequest!) { previewOrganizationMemberTransfer(request: $request) { userId } }", new { request });
        await Denied("mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }", new { request });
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
            await uow.Request(new CreateUserRequest { Username = second.Username, Password = second.Password });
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
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new ImportUsersRequest { Rows = rows });
            result.CreatedCount.ShouldBe(2);
            uow.DbContext.PersistingTransaction += _ => throw new InvalidOperationException("simulated persistence failure");
            await Should.ThrowAsync<InvalidOperationException>(async () => await uow.SaveChanges());
        }
        using var read = ScopedService.CreateScope();
        var names = rows.Select(x => x.Username).ToList();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Any(x => names.Contains(x.Username)).ShouldBeFalse();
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
        var (result, response) = await client.PostGqlRequest(Import, new { request = Request(rows) });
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

    [Fact]
    public async Task TransferPreviewAndCommitOnlyReplaceSourceAndRejectStaleSelection()
    {
        var (userId, source, other, target) = await CreateMember();
        var request = new { userIds = new[] { userId }, sourceOrgCode = source, targetOrgCode = target };
        using var client = SuperAdminClient;
        const string previewQuery = """
            query($request: TransferOrganizationMembersRequest!) {
                previewOrganizationMemberTransfer(request: $request) { userId username before after }
            }
            """;
        const string transfer = """
            mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }
            """;
        var (preview, _) = await client.PostGqlRequest(previewQuery, new { request });
        var row = preview["data"]!["previewOrganizationMemberTransfer"]![0]!;
        row["before"]!.AsArray().Select(x => (string)x!).ShouldBe([source, other]);
        row["after"]!.AsArray().Select(x => (string)x!).ShouldBe([other, target]);
        var (result, _) = await client.PostGqlRequest(transfer, new { request });
        ((bool)result["data"]!["transferOrganizationMembers"]!).ShouldBeTrue();
        var (stale, _) = await client.PostGqlRequest(transfer, new { request }, ignoreError: true);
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
        var (scheduled, _) = await client.PostGqlRequest(Edit, new { request = new { id = userId, deactivationDate = "2099-12-30" } });
        ((string)scheduled["data"]!["editUser"]!["deactivationDate"]!).ShouldBe("2099-12-30");
        using (var scope = ScopedService.CreateScope())
        {
            var user = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<User>().Single(x => x.Id == userId);
            user.DeactivationAt.ShouldBe(new DateTimeOffset(2099, 12, 31, 0, 0, 0, TimeSpan.FromHours(8)));
        }
        var (cancelled, _) = await client.PostGqlRequest(Edit,
            new { request = new { id = userId, deactivationDate = (string?)null } });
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

    [Fact]
    public async Task OutstandingApprovalsAreAdvisoryAndRemainAssignedWhenDisabled()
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
            }, uow);
            await uow.SaveChanges();
        }
        using var client = SuperAdminClient;
        const string checks = "query($userId: String!) { userHandoverItems(userId: $userId) { label count } }";
        var (preview, _) = await client.PostGqlRequest(checks, new { userId });
        ((int)preview["data"]!["userHandoverItems"]![0]!["count"]!).ShouldBe(1);
        var (edited, _) = await client.PostGqlRequest(Edit, new { request = new { id = userId, isEnable = false } });
        ((bool)edited["data"]!["editUser"]!["isEnable"]!).ShouldBeFalse();
        var (after, _) = await client.PostGqlRequest(checks, new { userId });
        JsonNode.DeepEquals(preview["data"]!, after["data"]!).ShouldBeTrue();
    }
}
