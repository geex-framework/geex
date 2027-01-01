using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests;

public partial class AuthorizationChangesTests
{
    private sealed record DirectoryMember(string Id, string Username, string? Nickname, string? TenantCode, string[] OrgCodes, string[] RoleNames);
    private sealed record DirectoryPageInfo(bool HasPreviousPage, bool HasNextPage);
    private sealed record DirectoryPage(int TotalCount, DirectoryPageInfo PageInfo, DirectoryMember[] Items)
    {
        public string[] Ids => Items.Select(row => row.Id).ToArray();
    }

    private static async Task<DirectoryPage> ReadDirectory(HttpClient manager, string name, string branch, string? tenant,
        int skip, int take, string[]? selected, bool descending = false)
    {
        var filter = new Dictionary<string, object>
        {
            ["username"] = new { contains = name },
            ["tenantCode"] = tenant == null ? new { @in = new string?[] { null, "" } } : new { eq = tenant },
            ["orgCodes"] = new { some = new { @in = new[] { branch } } }
        };
        if (selected != null) filter["id"] = new { @in = selected };
        var sort = new[] { new { id = descending ? "descend" : "ascend" } };
        var (result, _) = await manager.PostGqlRequest("""
            query userLists($skip: Int, $take: Int, $filter: IUserFilterInput, $sort: [IUserSortInput!]) {
              users(skip: $skip, take: $take, filter: $filter, sort: $sort) {
                totalCount pageInfo { hasPreviousPage hasNextPage }
                items { id username nickname roleNames tenantCode orgCodes }
              }
            }
            """, new { skip, take, filter, sort });
        return result["data"]!["users"]!.Deserialize<DirectoryPage>(JsonSerializerOptions.Web)!;
    }

    [Fact]
    public async Task TransferringSelectedMembersRechecksTheOperatorsRoleAndRefreshesBothRosters()
    {
        var (role, _, name) = await CreateMember();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var source = work.Attach(new Org("from" + ObjectId.GenerateNewId(), "包装"));
        var target = work.Attach(new Org("to" + ObjectId.GenerateNewId(), "质检"));
        await work.SaveChanges();
        var people = Enumerable.Range(1, 3).Select(i => work.Create(new CreateUserRequest
        {
            Username = $"{name}_{i}", Password = "Local-test-1",
            Organizations = [new(source.Id, source.Code)]
        }).Id).Order().ToArray();
        await work.SaveChanges();

        var transfer = IdentityPermission.UserPermission.AssignOrgs;
        await Authorize(role, "Role", QueryUsers, transfer);
        using var manager = UserClient(name);
        var first = await Roster(source.Code, skip: 0, take: 2);
        var second = await Roster(source.Code, skip: 2, take: 2);
        Assert.Equal(3, first.TotalCount);
        Assert.Equal(3, second.TotalCount);
        Assert.Equal(people, first.Ids.Concat(second.Ids).ToArray());
        var selected = new[] { first.Ids[0], second.Ids[0] };
        var original = await PreviewTransfer();

        await Authorize(role, "Role", QueryUsers);
        const string confirm = """
            mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }
            """;
        var (rejected, _) = await manager.PostGqlRequest(confirm, new { request = original }, ignoreError: true);
        Assert.Equal("AUTH_NOT_AUTHORIZED", ErrorCode(rejected));
        Assert.Equal(people, (await Roster(source.Code)).Ids);
        Assert.Equal(0, (await Roster(target.Code)).TotalCount);

        await Authorize(role, "Role", QueryUsers, transfer);
        var (saved, _) = await manager.PostGqlRequest(confirm, new { request = await PreviewTransfer() });
        Assert.True((bool)saved["data"]!["transferOrganizationMembers"]!);
        var remaining = await Roster(source.Code);
        var moved = await Roster(target.Code);
        Assert.Equal(1, remaining.TotalCount);
        Assert.Equal(people[1], Assert.Single(remaining.Ids));
        Assert.Equal(2, moved.TotalCount);
        Assert.Equal(selected, moved.Ids);
        Assert.Equal(0, (await Roster(source.Code, only: selected)).TotalCount);
        await TestExtensions.WriteBusinessEvidence(nameof(TransferringSelectedMembersRechecksTheOperatorsRoleAndRefreshesBothRosters),
            new { people, selected, denied = ErrorCode(rejected), remaining = remaining.Ids, moved = moved.Ids });

        Task<DirectoryPage> Roster(string code, int skip = 0, int take = 10, string[]? only = null) =>
            ReadDirectory(manager, name, code, null, skip, take, only);

        async Task<object> PreviewTransfer()
        {
            var sourceOrgId = source.Id;
            var sourceOrgCode = source.Code;
            var targetOrgId = target.Id;
            var targetOrgCode = target.Code;
            var (preview, _) = await manager.PostGqlRequest("""
                query($request: PreviewOrganizationMemberTransferRequest!) {
                  previewOrganizationMemberTransfer(request: $request) { userId revision before after }
                }
                """, new { request = new { sourceOrgId, sourceOrgCode, targetOrgId, targetOrgCode, userIds = selected } });
            var rows = preview["data"]!["previewOrganizationMemberTransfer"]!.AsArray();
            Assert.Equal(selected, rows.Select(row => (string)row!["userId"]!).Order().ToArray());
            foreach (var row in rows)
            {
                Assert.Equal(sourceOrgCode, (string?)Assert.Single(row!["before"]!.AsArray()));
                Assert.Equal(targetOrgCode, (string?)Assert.Single(row["after"]!.AsArray()));
            }
            var members = rows.Select(row => new { id = (string)row!["userId"]!, revision = (string)row["revision"]! }).ToArray();
            return new { sourceOrgId, sourceOrgCode, targetOrgId, targetOrgCode, members };
        }
    }

    [Fact]
    public async Task DirectoryPagesAndSelectedExportStayWithinTheTenantAndBranch()
    {
        var warehouse = "warehouse" + ObjectId.GenerateNewId();
        var local = await SeedDirectory("东仓");
        var other = await SeedDirectory("西仓");
        using var current = ScopedService.GetRequiredService<ICurrentTenant>().Change(local.Tenant);
        using var manager = UserClient(local.Manager);
        var expected = local.Members.OrderDescending(StringComparer.Ordinal).ToArray();

        var first = await Users(local.Tenant, 0);
        var second = await Users(local.Tenant, 2);
        Assert.Equal((3, false, true), (first.TotalCount, first.PageInfo.HasPreviousPage, first.PageInfo.HasNextPage));
        Assert.Equal((3, true, false), (second.TotalCount, second.PageInfo.HasPreviousPage, second.PageInfo.HasNextPage));
        Assert.Equal(expected, first.Ids.Concat(second.Ids).ToArray());
        Assert.All(first.Items.Concat(second.Items), row =>
        {
            Assert.Equal(local.Tenant, row.TenantCode);
            Assert.Equal("东仓" + row.Username, row.Nickname);
            Assert.Contains(warehouse, row.OrgCodes);
            Assert.Contains("东仓配货", row.RoleNames);
        });

        // A stale cross-page selection can still contain IDs outside the current branch or tenant.
        var selected = new[] { expected[2], local.Outside, other.Members[0], expected[0] };
        var export = await Users(local.Tenant, 0, selected);
        Assert.Equal(2, export.TotalCount);
        Assert.False(export.PageInfo.HasNextPage);
        Assert.Equal(new[] { expected[0], expected[2] }, export.Ids);
        var outside = await Users(other.Tenant, 0);
        Assert.Equal(0, outside.TotalCount);
        Assert.Empty(outside.Items);
        await TestExtensions.WriteBusinessEvidence(nameof(DirectoryPagesAndSelectedExportStayWithinTheTenantAndBranch),
            new { first, second, selected, exported = export.Ids, outside });

        Task<DirectoryPage> Users(string tenant, int skip, string[]? selection = null) =>
            ReadDirectory(manager, "picker", warehouse, tenant, skip, 2, selection, descending: true);

        async Task<(string Tenant, string Manager, string[] Members, string Outside)> SeedDirectory(string name)
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var code = "store" + ObjectId.GenerateNewId();
            work.Create(new CreateTenantRequest { Code = code, Name = name });
            await work.SaveChanges();
            using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var branch = work.Attach(new Org(warehouse, name));
            var office = work.Attach(new Org("office", "办公室"));
            var picker = work.Create(new CreateRoleRequest { RoleCode = "picking", RoleName = name + "配货" });
            var query = work.Create(new CreateRoleRequest
            {
                RoleCode = "directory", RoleName = "人事", AllowedPermissions = new List<AppPermission> { QueryUsers }
            });
            await work.SaveChanges();
            string Member(string username, Org org, string roleId) => work.Create(new CreateUserRequest
            {
                Username = username, Nickname = name + username, Password = "Local-test-1", RoleIds = [roleId],
                Organizations = [new(org.Id, org.Code)]
            }).Id;
            var managerId = Member("manager", branch, query.Id);
            var members = Enumerable.Range(1, 3).Select(i => Member("picker" + i, branch, picker.Id)).ToArray();
            var outsideId = Member("picker4", office, picker.Id);
            await work.SaveChanges();
            return (code, managerId, members, outsideId);
        }
    }

    [Fact]
    public async Task AWithdrawnManagementGrantStopsAReviewedRecallWithoutRemovingPersonalAccess()
    {
        var (role, _, name) = await CreateMember();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var first = work.Create(new CreateUserRequest { Username = name + "a", Password = "Local-test-1" });
        var other = work.Create(new CreateUserRequest { Username = name + "b", Password = "Local-test-1" });
        var notice = work.Attach(new Message("送货时间调整", MessageSeverityType.Info));
        await notice.DistributeAsync(first.Id, other.Id);
        await work.SaveChanges();

        using var manager = UserClient(name);
        using var recipient = UserClient(first.Username);
        using var peer = UserClient(other.Username);
        var (created, _) = await manager.PostGqlRequest("""
            mutation { createMessage(request: { text: "个人草稿" }) { id } }
            """);
        var draft = (string)created["data"]!["createMessage"]!["id"]!;
        await Authorize(role, "Role", MessagingPermission.Manage);
        var reviewed = Assert.Single(await List(first.Id))!;
        Assert.Equal(notice.Id, (string?)reviewed["id"]);

        await Authorize(role, "Role");
        Assert.Empty(await List(first.Id));
        Assert.Equal(draft, (string?)Assert.Single(await List())!["id"]);
        const string recall = """
            mutation($request: DeleteMessageDistributionsRequest!) {
              deleteMessageDistributions(request: $request)
            }
            """;
        object Selection(JsonNode item) => new
        {
            request = new { messageId = (string)item["id"]!, revision = (string)item["revision"]!, userIds = new[] { first.Id } }
        };
        var (denied, _) = await manager.PostGqlRequest(recall, Selection(reviewed), ignoreError: true);
        Assert.Equal(nameof(GeexExceptionType.NotFound), ErrorCode(denied));
        Assert.Equal(notice.Id, Assert.Single(await Unread(recipient)));
        Assert.Equal(notice.Id, Assert.Single(await Unread(peer)));

        await Authorize(role, "Role", MessagingPermission.Manage);
        var fresh = Assert.Single(await List(first.Id))!;
        var (saved, _) = await manager.PostGqlRequest(recall, Selection(fresh));
        Assert.True((bool)saved["data"]!["deleteMessageDistributions"]!);
        Assert.Empty(await List(first.Id));
        Assert.Equal(notice.Id, (string?)Assert.Single(await List(other.Id))!["id"]);
        var after = await Unread(recipient);
        var unaffected = await Unread(peer);
        Assert.Empty(after);
        Assert.Equal(notice.Id, Assert.Single(unaffected));
        await TestExtensions.WriteBusinessEvidence(nameof(AWithdrawnManagementGrantStopsAReviewedRecallWithoutRemovingPersonalAccess),
            new { draft, notice.Id, denied = ErrorCode(denied), after, unaffected });

        async Task<JsonArray> List(string? toUserId = null)
        {
            var (data, _) = await manager.PostGqlRequest("""
                query($toUserId: String, $ids: [String!]!) {
                  messages(toUserId: $toUserId, filter: { id: { in: $ids } }) { totalCount items { id revision } }
                }
                """, new { toUserId, ids = new[] { notice.Id, draft } });
            var page = data["data"]!["messages"]!;
            var items = page["items"]!.AsArray();
            Assert.Equal(items.Count, (int)page["totalCount"]!);
            return items;
        }

        static async Task<string[]> Unread(HttpClient client)
        {
            var (inbox, _) = await client.PostGqlRequest("query { unreadMessages(take: 10) { items { id } } }");
            return inbox["data"]!["unreadMessages"]!["items"]!.AsArray().Select(x => (string)x!["id"]!).ToArray();
        }
    }
}
