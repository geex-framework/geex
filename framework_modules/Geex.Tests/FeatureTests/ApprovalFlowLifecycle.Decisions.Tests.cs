using System.Net;
using System.Text.Json.Nodes;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Identity;
using Geex.Extensions.Messaging.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    [Theory]
    [InlineData("current")]
    [InlineData("repeat")]
    [InlineData("future")]
    [InlineData("flow")]
    [InlineData("invalid")]
    [InlineData("stale")]
    public async Task Saving_the_current_node_form_counts_as_review_for_withdrawal(string action)
    {
        var setup = await CreateFlow(withDraft: true, withEditableField: true, nodeCount: 2);
        using var first = UserClient(setup.Approver);
        using var second = UserClient(setup.Creator);
        using var scope = RootService.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var nodes = db.Collection<ApprovalFlowNode>();
        var next = (await nodes.Find(x => x.ApprovalFlowId == setup.FlowId && x.Index == 1).SingleAsync()).Id;
        Task<JsonNode> Save(string revision, string key = "reason", HttpStatusCode status = HttpStatusCode.OK) =>
            Execute(second, """
                mutation($nodeId: String!, $revision: String!, $key: String!) {
                  saveApprovalFlowNodeForm(nodeId: $nodeId, revision: $revision, values: [{key: $key, values: ["Draft B"]}]) { id }
                }
                """, new { nodeId = next, revision, key }, status);
        const string withdraw = """
            mutation($nodeId: String!, $revision: String!) {
              withdrawApprovalFlowNode(nodeId: $nodeId, revision: $revision) { id }
            }
            """;
        var initial = await ReadFlowRevision(second, setup.FlowId);
        if (action == "future") Assert.Null((await Save(initial))["errors"]);
        var approved = await Execute(first, ApproveNode, new
        {
            request = new { nodeId = setup.NodeId, revision = await ReadFlowRevision(first, setup.FlowId), message = "ok" }
        }, HttpStatusCode.OK);
        Assert.Null(approved["errors"]);
        var active = await ReadFlowRevision(second, setup.FlowId);
        var reviewed = action is "current" or "repeat";
        if (reviewed)
        {
            Assert.Null((await Save(active))["errors"]);
            if (action == "repeat") Assert.Null((await Save(await ReadFlowRevision(second, setup.FlowId)))["errors"]);
            await Execute(first, withdraw, new { nodeId = setup.NodeId, revision = active }, HttpStatusCode.Conflict);
        }
        else if (action == "flow")
        {
            var edited = await Execute(second, """
                mutation($id: String!, $revision: String!) {
                  saveApprovalFlowForm(id: $id, revision: $revision, values: [{key: "amount", values: ["200"]}]) { id }
                }
                """, new { id = setup.FlowId, revision = active }, HttpStatusCode.OK);
            Assert.Null(edited["errors"]);
        }
        else if (action == "invalid") await Save(active, "unknown", HttpStatusCode.BadRequest);
        else if (action == "stale") await Save(initial, status: HttpStatusCode.Conflict);

        var latest = await ReadFlowRevision(first, setup.FlowId);
        if (reviewed || action == "flow") Assert.NotEqual(active, latest);
        else Assert.Equal(active, latest);
        var result = await Execute(first, withdraw, new { nodeId = setup.NodeId, revision = latest });
        var flow = await db.Collection<ApprovalFlow>().Find(x => x.Id == setup.FlowId).SingleAsync();
        var previous = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();
        var saved = await nodes.Find(x => x.Id == next).SingleAsync();
        var logs = await db.Collection<ApprovalFlowNodeLog>()
            .Find(x => x.ApprovalFlowNodeId == next || x.ApprovalFlowNodeId == setup.NodeId).ToListAsync();
        var views = logs.Count(x => x.ApprovalFlowNodeId == next && x.LogType == ApprovalFlowNodeLogType.View);
        var edits = logs.Count(x => x.ApprovalFlowNodeId == next && x.LogType == ApprovalFlowNodeLogType.Edit);
        var withdrawals = logs.Count(x => x.ApprovalFlowNodeId == setup.NodeId && x.LogType == ApprovalFlowNodeLogType.Withdraw);
        var viewed = saved.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed);
        await TestExtensions.WriteBusinessEvidence(nameof(Saving_the_current_node_form_counts_as_review_for_withdrawal),
            new { action, setup.FlowId, setup.NodeId, next, initial, active, latest, flow.Revision, flow.ActiveIndex,
                previous.ApprovalTime, viewed, views, edits, withdrawals, saved.FormValues });
        Assert.Equal(reviewed, viewed);
        Assert.Equal(reviewed ? 1 : 0, views);
        Assert.Equal(action switch { "repeat" => 2, "current" or "future" or "flow" => 1, _ => 0 }, edits);
        Assert.Equal(reviewed ? 0 : 1, withdrawals);
        Assert.Equal(reviewed ? 1 : 0, flow.ActiveIndex);
        Assert.Equal(reviewed, previous.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Approved));
        Assert.Equal(reviewed, previous.ApprovalTime.HasValue);
        if (reviewed || action == "future")
            Assert.Equal("Draft B", Assert.Single(Assert.Single(saved.FormValues).Values));
        else Assert.Empty(saved.FormValues);
        if (reviewed)
        {
            Assert.Contains("查阅", result["errors"]![0]!["message"]!.GetValue<string>());
            Assert.Equal(latest, flow.Revision);
        }
        else
        {
            Assert.Null(result["errors"]);
            Assert.NotEqual(latest, flow.Revision);
        }
    }

    [Theory]
    [InlineData("current")]
    [InlineData("history")]
    [InlineData("legacy")]
    [InlineData("logs")]
    public async Task Completed_consultation_prevents_withdrawal_without_a_separate_view_request(string storage)
    {
        var setup = await CreateFlow(nodeCount: 2);
        using var first = UserClient(setup.Approver);
        using var second = UserClient(setup.Creator);
        var revision = await ReadFlowRevision(first, setup.FlowId);
        var approved = await Execute(first, ApproveNode, new { request = new { nodeId = setup.NodeId, revision, message = "ok" } }, HttpStatusCode.OK);
        Assert.Null(approved["errors"]);
        using var scope = RootService.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var nodes = db.Collection<ApprovalFlowNode>();
        var nodeId = (await nodes.Find(x => x.ApprovalFlowId == setup.FlowId && x.Index == 1).SingleAsync()).Id;
        revision = await ReadFlowRevision(second, setup.FlowId);
        var asked = await Execute(second, """
            mutation($nodeId: String!, $users: [String!]!, $revision: String!) {
              consultApprovalFlowNodeUsers(nodeId: $nodeId, userIds: $users, message: "Check", revision: $revision) {
                consultations { id }
              }
            }
            """, new { nodeId, users = new[] { setup.ApproverId }, revision }, HttpStatusCode.OK);
        Assert.Null(asked["errors"]);
        var question = (string)asked["data"]!["consultApprovalFlowNodeUsers"]!["consultations"]![0]!["id"]!;
        if (storage != "current")
        {
            var change = Builders<ApprovalFlowNode>.Update.Set(x => x.NodeStatus, ApprovalFlowNodeStatus.Started | ApprovalFlowNodeStatus.Consulting);
            if (storage == "legacy")
            {
                change = change.Unset(x => x.Consultations);
                question = nodeId;
            }
            await nodes.UpdateOneAsync(x => x.Id == nodeId, change);
        }
        var reply = await Execute(first, """
            mutation($nodeId: String!, $question: String!) {
              replyApprovalFlowNode(nodeId: $nodeId, consultationId: $question, message: "Checked") { id }
            }
            """, new { nodeId, question }, HttpStatusCode.OK);
        Assert.Null(reply["errors"]);
        if (storage == "logs")
            await nodes.UpdateOneAsync(x => x.Id == nodeId, Builders<ApprovalFlowNode>.Update.Unset(x => x.Consultations));
        if (storage is "history" or "legacy")
            await db.Collection<ApprovalFlowNodeLog>().DeleteManyAsync(x => x.ApprovalFlowNodeId == nodeId);
        var completed = await nodes.Find(x => x.Id == nodeId).SingleAsync();
        Assert.False(completed.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Consulting));
        Assert.Equal(storage == "current", completed.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed));
        revision = await ReadFlowRevision(first, setup.FlowId);
        var denied = await Execute(first, """
            mutation($nodeId: String!, $revision: String!) {
              withdrawApprovalFlowNode(nodeId: $nodeId, revision: $revision) { id }
            }
            """, new { nodeId = setup.NodeId, revision }, HttpStatusCode.BadRequest);
        Assert.Contains("查阅", (string)denied["errors"]![0]!["message"]!);
        var current = await db.Collection<ApprovalFlow>().Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal(revision, current.Revision);
        Assert.Equal(1, current.ActiveIndex);
    }

    private const string CopyNode = """
        mutation($nodeId: String!, $userIds: [String!]!, $revision: String!) {
          carbonCopyApprovalFlowNode(nodeId: $nodeId, userIds: $userIds, revision: $revision) { id carbonCopyUserIds }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Withdrawal_cannot_replay_an_earlier_approval_or_undo_a_viewed_step(bool copy)
    {
        var setup = await CreateFlow(nodeCount: 2);
        using var actor = UserClient(setup.Approver);
        using var next = UserClient(setup.Creator);
        var nodeId = setup.NodeId;
        const string withdraw = """
            mutation($nodeId: String!, $revision: String!) {
              withdrawApprovalFlowNode(nodeId: $nodeId, revision: $revision) { id approvalComment approvalTime }
            }
            """;

        async Task<string> Approve(string message)
        {
            var revision = await ReadFlowRevision(actor, setup.FlowId);
            var result = await Execute(actor, ApproveNode, new { request = new { nodeId, revision, message } }, HttpStatusCode.OK);
            Assert.Null(result["errors"]);
            return await ReadFlowRevision(actor, setup.FlowId);
        }

        var original = new { nodeId, revision = await Approve("A") };
        var first = await Execute(actor, withdraw, original, HttpStatusCode.OK);
        Assert.Null(first["errors"]);
        Assert.Null(first["data"]!["withdrawApprovalFlowNode"]!["approvalTime"]);
        var second = await Approve("B");
        Assert.NotEqual(original.revision, second);
        var replay = await Execute(actor, withdraw, original, HttpStatusCode.Conflict);
        Assert.Equal("Conflict", replay["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());

        using var scope = RootService.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        var flow = await db.Collection<ApprovalFlow>().Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal(second, flow.Revision);
        Assert.Equal(1, flow.ActiveIndex);
        var nodes = await db.Collection<ApprovalFlowNode>().Find(x => x.ApprovalFlowId == setup.FlowId).SortBy(x => x.Index).ToListAsync();
        Assert.Equal("B", nodes[0].ApprovalComment);
        Assert.True(nodes[0].NodeStatus.HasFlag(ApprovalFlowNodeStatus.Approved));
        var logs = await db.Collection<ApprovalFlowNodeLog>().Find(x => x.ApprovalFlowNodeId == nodeId).ToListAsync();
        Assert.Single(logs, x => x.LogType == ApprovalFlowNodeLogType.Withdraw);
        Assert.Equal(2, logs.Count(x => x.LogType == ApprovalFlowNodeLogType.Approve));

        var viewed = copy
            ? await Execute(next, CopyNode, new { nodeId = nodes[1].Id, userIds = new[] { setup.ApproverId }, revision = second }, HttpStatusCode.OK)
            : await Execute(next, "mutation($id: String!) { markApprovalFlowNodeViewed(nodeId: $id) }",
                new { id = nodes[1].Id }, HttpStatusCode.OK);
        Assert.Null(viewed["errors"]);
        var nextId = nodes[1].Id;
        var nextNode = await db.Collection<ApprovalFlowNode>().Find(x => x.Id == nextId).SingleAsync();
        Assert.True(nextNode.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed));
        var current = await ReadFlowRevision(actor, setup.FlowId);
        Assert.NotEqual(second, current);
        var denied = await Execute(actor, withdraw, new { nodeId, revision = current }, HttpStatusCode.BadRequest);
        Assert.Contains("查阅", denied["errors"]![0]!["message"]!.GetValue<string>());
        Assert.Equal(current, await ReadFlowRevision(actor, setup.FlowId));
    }

    [Fact]
    public async Task Rejection_requires_a_reason_before_reopening_the_path_and_records_the_decision_time()
    {
        var setup = await CreateFlow(nodeCount: 2);
        using var client = UserClient(setup.Approver);
        var revision = await ReadFlowRevision(client, setup.FlowId);
        const string reject = """
            mutation($id: String!, $revision: String!, $reason: String!) {
              rejectApprovalFlowNode(nodeId: $id, targetNodeId: $id, message: $reason, revision: $revision) {
                approvalComment approvalTime
              }
            }
            """;
        var denied = await Execute(client, reject, new { id = setup.NodeId, revision, reason = "   " }, HttpStatusCode.BadRequest);
        Assert.Contains("驳回意见", denied["errors"]![0]!["message"]!.GetValue<string>());
        Assert.Equal(revision, await ReadFlowRevision(client, setup.FlowId));
        using var scope = RootService.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
        Assert.False(await db.Collection<ApprovalFlowNodeLog>()
            .Find(x => x.ApprovalFlowNodeId == setup.NodeId && x.LogType == ApprovalFlowNodeLogType.Reject).AnyAsync());

        var result = await Execute(client, reject, new { id = setup.NodeId, revision, reason = "Revise" }, HttpStatusCode.OK);
        Assert.Null(result["errors"]);
        Assert.NotNull(result["data"]!["rejectApprovalFlowNode"]!["approvalTime"]);
        var node = await db.Collection<ApprovalFlowNode>().Find(x => x.Id == setup.NodeId).SingleAsync();
        Assert.Equal("Revise", node.ApprovalComment);
        Assert.NotNull(node.ApprovalTime);
    }

    [Fact]
    public async Task Carbon_copy_commits_the_reviewed_recipients_together_once()
    {
        var setup = await CreateFlow(withEditableField: true);
        using var actor = UserClient(setup.Approver);
        using var creator = UserClient(setup.Creator);
        var third = await CreateUser();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visibility = work.DbContext.DisableAllDataFilters();
        var recipient = work.Query<IUser>().Single(x => x.Username == third).Id;
        var db = work.DbContext;
        var flows = db.Collection<ApprovalFlow>();
        var nodes = db.Collection<ApprovalFlowNode>();
        var logs = db.Collection<ApprovalFlowNodeLog>();
        var refs = db.Collection<ApprovalFlowUserRef>();
        var messages = db.Collection<Message>();
        var before = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal("100", Assert.Single(Assert.Single(before.FormValues).Values));
        var revision = await ReadFlowRevision(actor, setup.FlowId);
        var edit = await Execute(creator, """
            mutation($id: String!, $revision: String!) {
              saveApprovalFlowForm(id: $id, revision: $revision, values: [{key: "amount", values: ["200"]}]) { id }
            }
            """, new { id = setup.FlowId, revision }, HttpStatusCode.OK);
        Assert.Null(edit["errors"]);
        var latest = await ReadFlowRevision(actor, setup.FlowId);
        Assert.NotEqual(revision, latest);

        Task<JsonNode> Copy(string reviewed, HttpStatusCode status, params string[] userIds) =>
            Execute(actor, CopyNode, new { nodeId = setup.NodeId, userIds, revision = reviewed }, status);
        var stale = await Copy(revision, HttpStatusCode.Conflict, setup.CreatorId, recipient);
        Assert.Equal("Conflict", stale["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());
        await Copy(latest, HttpStatusCode.BadRequest);
        await Copy(latest, HttpStatusCode.BadRequest, recipient, " ");
        await Copy(latest, HttpStatusCode.BadRequest, recipient, ObjectId.GenerateNewId().ToString());

        var after = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal(latest, after.Revision);
        Assert.Equal("200", Assert.Single(Assert.Single(after.FormValues).Values));
        var unchanged = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();
        Assert.Empty(unchanged.CarbonCopyUserIds);
        Assert.False(unchanged.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed));
        var copied = Builders<ApprovalFlowNodeLog>.Filter.Where(x => x.ApprovalFlowNodeId == setup.NodeId &&
            x.LogType == ApprovalFlowNodeLogType.CarbonCopy);
        var recipients = Builders<ApprovalFlowUserRef>.Filter.Where(x => x.ApprovalFlowId == setup.FlowId &&
            x.OwnershipType == ApprovalFlowOwnershipType.CarbonCopy);
        var notices = Builders<Message>.Filter.Where(x => x.Title.Contains(before.Name) && x.Title.Contains("抄送"));
        Assert.False(await logs.Find(copied).AnyAsync());
        Assert.False(await refs.Find(recipients).AnyAsync());
        Assert.False(await messages.Find(notices).AnyAsync());

        var accepted = await Copy(latest, HttpStatusCode.OK, recipient, setup.CreatorId, recipient);
        Assert.Null(accepted["errors"]);
        string[] expected = [recipient, setup.CreatorId];
        Assert.Equal(expected, accepted["data"]!["carbonCopyApprovalFlowNode"]!["carbonCopyUserIds"]!.AsArray().Select(x => x!.GetValue<string>()));
        var current = await ReadFlowRevision(actor, setup.FlowId);
        Assert.NotEqual(latest, current);
        await Copy(latest, HttpStatusCode.Conflict, recipient, setup.CreatorId);
        await Copy(current, HttpStatusCode.BadRequest, setup.ApproverId, recipient);
        Assert.Equal(current, await ReadFlowRevision(actor, setup.FlowId));
        Assert.Equal(expected, (await nodes.Find(x => x.Id == setup.NodeId).SingleAsync()).CarbonCopyUserIds);
        Assert.Equal(expected.Order(), (await logs.Find(copied).ToListAsync()).Select(x => x.ToUserId).Order());
        Assert.Equal(expected.Order(), (await refs.Find(recipients).ToListAsync()).Select(x => x.UserId).Order());
        var notice = await messages.Find(notices).SingleAsync();
        var deliveries = await db.Collection<MessageDistribution>().Find(x => x.MessageId == notice.Id).ToListAsync();
        Assert.Equal(expected.Order(), deliveries.Select(x => x.ToUserId).Order());
    }

    [Theory]
    [InlineData("saveApprovalFlowForm(id: $id, revision: \"old\", values: []) { id }")]
    [InlineData("finishApprovalFlow(id: $id, revision: \"old\")")]
    [InlineData("editApprovalFlow(request: {id: $id, revision: \"old\", nodes: [], name: \"Review\", description: \"\"}) { id }")]
    public async Task Missing_flow_returns_a_stable_business_error(string action)
    {
        using var actor = UserClient(await CreateUser());
        var body = await Execute(actor, "mutation($id: String!) { " + action + " }",
            new { id = ObjectId.GenerateNewId().ToString() }, HttpStatusCode.BadRequest);
        var error = Assert.Single(body["errors"]!.AsArray())!;
        Assert.Equal("VALIDATION_ERROR", error["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal("审批流程不存在或无权访问.", error["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task Finish_checks_revision_and_completed_nodes_without_blocking_automatic_finish()
    {
        var setup = await CreateFlow();
        using var creator = UserClient(setup.Creator);
        const string finish = """
            mutation($id: String!, $revision: String!) { finishApprovalFlow(id: $id, revision: $revision) }
            """;
        var revision = await ReadFlowRevision(creator, setup.FlowId);
        var incomplete = await Execute(creator, finish, new { id = setup.FlowId, revision }, HttpStatusCode.BadRequest);
        Assert.Equal("全部有效节点通过后才能完成流程.", Assert.Single(incomplete["errors"]!.AsArray())!["message"]!.GetValue<string>());

        var saved = await Execute(creator, """
            mutation($id: String!, $revision: String!) {
              saveApprovalFlowForm(id: $id, revision: $revision, values: []) { id }
            }
            """, new { id = setup.FlowId, revision });
        Assert.Null(saved["errors"]);
        var stale = await Execute(creator, finish, new { id = setup.FlowId, revision }, HttpStatusCode.Conflict);
        Assert.Equal("Conflict", Assert.Single(stale["errors"]!.AsArray())!["extensions"]!["code"]!.GetValue<string>());

        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var filters = work.DbContext.DisableAllDataFilters();
            Assert.Equal(ApprovalFlowStatus.Processing, work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId).Status);
            var node = work.Query<ApprovalFlowNode>().Single(x => x.Id == setup.NodeId);
            node.NodeStatus |= ApprovalFlowNodeStatus.Approved;
            await work.SaveChanges();
        }

        var current = await ReadFlowRevision(creator, setup.FlowId);
        var finished = await Execute(creator, finish, new { id = setup.FlowId, revision = current });
        Assert.Null(finished["errors"]);
        Assert.True(finished["data"]!["finishApprovalFlow"]!.GetValue<bool>());
        using (var scope = RootService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var filters = work.DbContext.DisableAllDataFilters();
            Assert.Equal(ApprovalFlowStatus.Finished, work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId).Status);
        }

        var automatic = await CreateFlow();
        using var lastApprover = UserClient(automatic.Approver);
        var approved = await Execute(lastApprover, ApproveNode, new
        {
            request = new { nodeId = automatic.NodeId, revision = await ReadFlowRevision(lastApprover, automatic.FlowId), message = "OK" }
        });
        Assert.Null(approved["errors"]);
        using var read = RootService.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visible = db.DbContext.DisableAllDataFilters();
        Assert.Equal(ApprovalFlowStatus.Finished, db.Query<ApprovalFlow>().Single(x => x.Id == automatic.FlowId).Status);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Adjacent_nodes_keep_the_current_step_at_both_boundaries(int size)
    {
        var setup = await CreateFlow(nodeCount: size);
        using var actor = UserClient(setup.Creator);
        var result = await Execute(actor, """
            query($id: String!) {
              approvalFlowById(id: $id) {
                activeNode { id previousNode { id } }
                nodes { id previousNode { id } nextNode { id } }
              }
            }
            """, new { id = setup.FlowId }, HttpStatusCode.OK);
        Assert.Null(result["errors"]);
        var flow = result["data"]!["approvalFlowById"]!;
        Assert.Equal(setup.NodeId, flow["activeNode"]!["id"]!.GetValue<string>());
        Assert.Null(flow["activeNode"]!["previousNode"]);
        var rows = flow["nodes"]!.AsArray();
        Assert.Equal(size, rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i]!.AsObject();
            Assert.True(row.ContainsKey("previousNode") && row.ContainsKey("nextNode"));
            Assert.Equal(i == 0 ? null : rows[i - 1]!["id"]!.GetValue<string>(), row["previousNode"]?["id"]?.GetValue<string>());
            Assert.Equal(i + 1 == size ? null : rows[i + 1]!["id"]!.GetValue<string>(), row["nextNode"]?["id"]?.GetValue<string>());
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Active_node_selection_batches_each_requested_path(bool adjacent, int expectedReads)
    {
        var setup = await CreateFlow(nodeCount: 2);
        using var actor = UserClient(setup.Creator);
        var expected = new Dictionary<string, string> { [setup.FlowId] = setup.NodeId };
        for (var i = 0; i < 2; i++)
        {
            var response = await Execute(actor, """
                mutation($request: CreateApprovalFlowRequest!) {
                  createApprovalFlow(request: $request) { id activeNode { id } }
                }
                """, new { request = new { requestNo = Guid.NewGuid().ToString(), name = $"Review {i}",
                    nodes = new[] { new { name = "Review", auditUserId = setup.ApproverId } } } }, HttpStatusCode.OK);
            Assert.Null(response["errors"]);
            var created = response["data"]!["createApprovalFlow"]!;
            expected.Add(created["id"]!.GetValue<string>(), created["activeNode"]!["id"]!.GetValue<string>());
        }

        using var scope = RootService.CreateScope();
        var nodes = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<ApprovalFlowNode>();
        var db = nodes.Database;
        var enabled = RootService.GetRequiredService<GeexCoreModuleOptions>().AutoBatchLoad;
        var log = db.GetCollection<BsonDocument>("system.profile");
        var reads = new BsonDocument("ns", nodes.CollectionNamespace.FullName)
        {
            { "$or", new BsonArray { new BsonDocument("command.find", nodes.CollectionNamespace.CollectionName),
                new BsonDocument("command.aggregate", nodes.CollectionNamespace.CollectionName) } }
        };
        if (enabled)
        {
            Assert.StartsWith("geex_approval_", db.DatabaseNamespace.DatabaseName);
            Assert.Equal(0, (await db.RunCommandAsync<BsonDocument>(new BsonDocument("profile", -1)))["was"].AsInt32);
            await db.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 2));
        }
        try
        {
            var before = enabled ? await log.CountDocumentsAsync(reads) : 0;
            var result = await Execute(actor, """
                query($creator: String!, $adjacent: Boolean!) {
                  approvalFlow(request: {creatorUserId: $creator}, take: 3) {
                    items { id activeNode { id previousNode @include(if: $adjacent) { id } nextNode @include(if: $adjacent) { index } } }
                  }
                }
                """, new { creator = setup.CreatorId, adjacent }, HttpStatusCode.OK);
            Assert.Null(result["errors"]);
            foreach (var item in result["data"]!["approvalFlow"]!["items"]!.AsArray())
            {
                Assert.True(expected.Remove(item!["id"]!.GetValue<string>(), out var id));
                var active = item["activeNode"]!.AsObject();
                Assert.Equal(id, active["id"]!.GetValue<string>());
                Assert.Equal(adjacent, active.ContainsKey("nextNode"));
                Assert.Null(active["previousNode"]);
                Assert.Equal(adjacent && id == setup.NodeId ? 1 : (int?)null, active["nextNode"]?["index"]?.GetValue<int>());
            }
            Assert.Empty(expected);
            if (enabled) Assert.Equal(expectedReads, await log.CountDocumentsAsync(reads) - before);
        }
        finally
        {
            if (enabled) await db.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 0));
        }
    }
}
