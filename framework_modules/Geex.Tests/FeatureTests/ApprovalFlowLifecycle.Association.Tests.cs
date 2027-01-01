using System.Text.Json;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Volo.Abp;

namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("", true)]
    [InlineData("  ", true)]
    public async Task Standalone_blank_association_replays_the_original_input_and_finishes(string? id, bool legacy)
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var reviewer = work.Query<IUser>().Single(x => x.Username == username).Id;
        var name = "Standalone " + ObjectId.GenerateNewId();
        var requestNo = Guid.NewGuid().ToString();
        object Input(string? associatedEntityId) => new
        {
            request = new { requestNo, name, associatedEntityId, nodes = new[] { new { name = "Review", auditUserId = reviewer } } }
        };
        using var client = UserClient(username);
        var flowId = CreatedFlowId(await Execute(client, SubmitStandalone, Input(id)));
        var documents = work.DbContext.DefaultDb.GetCollection<BsonDocument>(nameof(ApprovalFlow));
        var filter = Builders<BsonDocument>.Filter.Eq("Name", name);
        if (legacy)
            await documents.UpdateOneAsync(filter, Builders<BsonDocument>.Update.Set("AssociatedEntityId", id));

        var before = await documents.Find(filter).SingleAsync();
        Assert.Equal(flowId, CreatedFlowId(await Execute(client, SubmitStandalone, Input(id))));
        var changed = await Execute(client, SubmitStandalone, Input(id == null ? "  " : null));
        Assert.Contains("内容", Assert.Single(changed["errors"]!.AsArray())!["message"]!.GetValue<string>());
        var detail = await Execute(client,
            "query($id: String!) { approvalFlowById(id: $id) { revision associatedEntityId } }", new { id = flowId });
        Assert.Null(detail["errors"]);
        var flowDetail = detail["data"]!["approvalFlowById"]!;
        Assert.Null(flowDetail["associatedEntityId"]);
        var revision = flowDetail["revision"]!.GetValue<string>();
        Assert.Equal(before, await documents.Find(filter).SingleAsync());

        var node = await work.DbContext.Collection<ApprovalFlowNode>().Find(x => x.ApprovalFlowId == flowId).SingleAsync();
        var approved = await Execute(client, ApproveNode, new { request = new { nodeId = node.Id, revision, message = "OK" } });
        Assert.Null(approved["errors"]);
        Assert.Equal(flowId, CreatedFlowId(await Execute(client, SubmitStandalone, Input(id))));
        var completed = await documents.Find(filter).SingleAsync();
        Assert.Equal(before["StartRequestHash"], completed["StartRequestHash"]);
        if (legacy)
            Assert.Equal(id, before["AssociatedEntityId"].AsString);
        else
            Assert.True(before["AssociatedEntityId"].IsBsonNull);

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var flow = saved.Query<ApprovalFlow>().Single(x => x.Id == flowId);
        Assert.Equal(ApprovalFlowStatus.Finished, flow.Status);
        var logs = Assert.Single(flow.Nodes.ToList()).ChatLogs.ToList();
        Assert.Single(logs, log => log.LogType == ApprovalFlowNodeLogType.FlowCreated);
        Assert.Single(logs, log => log.LogType == ApprovalFlowNodeLogType.Approve);
        Assert.Single(logs, log => log.LogType == ApprovalFlowNodeLogType.FlowFinished);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Editing_with_a_blank_id_preserves_the_original_association(bool linked)
    {
        var setup = await CreateFlow(associated: linked);
        var flows = ScopedService.GetRequiredService<IUnitOfWork>().DbContext.Collection<ApprovalFlow>();
        if (!linked)
            await flows.UpdateOneAsync(x => x.Id == setup.FlowId, Builders<ApprovalFlow>.Update.Set(x => x.AssociatedEntityId, "  "));

        using var creator = UserClient(setup.Creator);
        var original = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        var variables = JsonSerializer.SerializeToNode(EditFlowVariables(setup, original.Revision))!;
        variables["request"]!["associatedEntityId"] = "  ";
        var result = await Execute(creator, EditFlow, variables);
        var stored = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        if (linked)
        {
            Assert.Equal("流程创建后关联对象保持固定.", Assert.Single(result["errors"]!.AsArray())!["message"]!.GetValue<string>());
            Assert.Equal(original.Revision, stored.Revision);
            Assert.Equal(original.Name, stored.Name);
        }
        else
        {
            Assert.Null(result["errors"]);
            Assert.Equal("Renamed", stored.Name);
        }
        Assert.Equal(setup.EntityId, stored.AssociatedEntityId);
        Assert.Equal(original.AssociatedEntityType, stored.AssociatedEntityType);
    }

    [Theory]
    [InlineData("missingId")]
    [InlineData("blankId")]
    [InlineData("missingType")]
    public async Task Incomplete_association_rejects_final_approval_before_the_draft_or_decision_changes(string missing)
    {
        var setup = await CreateFlow(associated: true, withDraft: true);
        var db = ScopedService.GetRequiredService<IUnitOfWork>().DbContext;
        var update = Builders<ApprovalFlow>.Update;
        var flows = db.Collection<ApprovalFlow>();
        var nodes = db.Collection<ApprovalFlowNode>();
        var damaged = await flows.UpdateOneAsync(x => x.Id == setup.FlowId, missing switch
        {
            "missingType" => update.Unset(x => x.AssociatedEntityType),
            "blankId" => update.Set(x => x.AssociatedEntityId, "  "),
            _ => update.Unset(x => x.AssociatedEntityId)
        });
        Assert.Equal(1, damaged.ModifiedCount);
        var original = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        var draft = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();

        using (var scope = RootService.CreateScope())
        {
            using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(setup.ApproverId);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
            var node = flow.ActiveNode!;
            List<ApprovalFormValue> values = [new() { Key = "reason", Values = ["Reviewed"] }];
            var error = await Assert.ThrowsAsync<UserFriendlyException>(() => node.Approve(new()
            {
                NodeId = setup.NodeId, Revision = flow.Revision, Message = "OK", Values = values
            }));
            Assert.Equal("流程关联对象信息不完整.", error.Message);
            Assert.Equal("Draft", Assert.Single(Assert.Single(node.FormValues).Values));
            Assert.Equal(draft.NodeStatus, node.NodeStatus);
            Assert.Equal(ApprovalFlowStatus.Processing, flow.Status);
            await work.SaveChanges();
        }

        var stored = await flows.Find(x => x.Id == setup.FlowId).SingleAsync();
        var saved = await nodes.Find(x => x.Id == setup.NodeId).SingleAsync();
        Assert.Equal(original.Revision, stored.Revision);
        Assert.Equal(ApprovalFlowStatus.Processing, stored.Status);
        Assert.Equal(draft.Revision, saved.Revision);
        Assert.Equal(draft.NodeStatus, saved.NodeStatus);
        Assert.Equal("Draft", Assert.Single(Assert.Single(saved.FormValues).Values));
        Assert.Equal(ApproveStatus.Submitted, (await db.Collection<LifecycleApprovalEntity>()
            .Find(x => x.Id == setup.EntityId).SingleAsync()).ApproveStatus);
        Assert.False(await db.Collection<ApprovalFlowNodeLog>().Find(x => x.ApprovalFlowNodeId == setup.NodeId &&
            (x.LogType == ApprovalFlowNodeLogType.Approve || x.LogType == ApprovalFlowNodeLogType.FlowFinished)).AnyAsync());
    }

    [Theory]
    [InlineData("start")]
    [InlineData("finish")]
    [InlineData("close")]
    public async Task Direct_lifecycle_transitions_reject_an_incomplete_association(string transition)
    {
        var setup = await CreateFlow(creatorIsApprover: true, associated: true);
        var db = ScopedService.GetRequiredService<IUnitOfWork>().DbContext;
        await db.Collection<ApprovalFlow>().UpdateOneAsync(x => x.Id == setup.FlowId,
            Builders<ApprovalFlow>.Update.Unset(x => x.AssociatedEntityId));
        if (transition == "finish")
            await db.Collection<ApprovalFlowNode>().UpdateOneAsync(x => x.Id == setup.NodeId,
                Builders<ApprovalFlowNode>.Update.Set(x => x.NodeStatus, ApprovalFlowNodeStatus.Approved));

        using var scope = RootService.CreateScope();
        using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(setup.ApproverId);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        var revision = flow.Revision;
        var error = await Assert.ThrowsAsync<UserFriendlyException>(() => transition switch
        {
            "start" => flow.Start(),
            "finish" => flow.Finish(),
            _ => flow.CloseAsync(setup.NodeId, revision)
        });
        Assert.Equal("流程关联对象信息不完整.", error.Message);
        await work.SaveChanges();
        var stored = await db.Collection<ApprovalFlow>().Find(x => x.Id == setup.FlowId).SingleAsync();
        Assert.Equal(ApprovalFlowStatus.Processing, stored.Status);
        Assert.Equal(revision, stored.Revision);
    }
}
