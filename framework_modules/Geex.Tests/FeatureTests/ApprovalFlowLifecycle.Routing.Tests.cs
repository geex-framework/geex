using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Storage;
using Geex.Extensions.Identity;
using Geex.Extensions.ApprovalFlows;
using System.Net;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;

namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    [Theory]
    [InlineData("reject")]
    [InlineData("transfer")]
    [InlineData("close")]
    public async Task Decision_after_another_view_requires_review(string action)
    {
        var setup = await CreateFlow();
        using var client = UserClient(setup.Approver);
        var revision = await ReadFlowRevision(client, setup.FlowId);
        await Execute(client, $"mutation {{ markApprovalFlowNodeViewed(nodeId: \"{setup.NodeId}\") }}");
        var actual = await ReadFlowRevision(client, setup.FlowId);
        Assert.NotEqual(revision, actual);
        var args = $"nodeId: \"{setup.NodeId}\", revision: \"{revision}\"";
        var decision = action switch
        {
            "reject" => $"rejectApprovalFlowNode({args}, message: \"revise\", targetNodeId: \"{setup.NodeId}\") {{ id }}",
            "transfer" => $"transferApprovalFlowNode({args}, userId: \"{setup.CreatorId}\") {{ id }}",
            _ => $"closeApprovalFlow({args})"
        };
        var stale = await Execute(client, "mutation { " + decision + " }", expectedStatus: HttpStatusCode.Conflict);
        Assert.Equal("Conflict", stale["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal(actual, await ReadFlowRevision(client, setup.FlowId));
    }

    [Fact]
    public async Task Rejecting_the_current_node_only_reopens_that_node()
    {
        var setup = await CreateFlow();
        using var client = UserClient(setup.Approver);
        var revision = await ReadFlowRevision(client, setup.FlowId);
        var response = await Execute(client, $$"""
            mutation {
              rejectApprovalFlowNode(nodeId: "{{setup.NodeId}}", targetNodeId: "{{setup.NodeId}}",
                message: "revise", revision: "{{revision}}") { id }
            }
            """);
        Assert.Null(response["errors"]);
        var read = await Execute(client, $$"""
            query { approvalFlowById(id: "{{setup.FlowId}}") { rejectTargetNodeIds activeNode { id } nodes { id } } }
            """);
        var flow = read["data"]!["approvalFlowById"]!;
        Assert.Equal(2, flow["nodes"]!.AsArray().Count);
        var active = flow["activeNode"]!["id"]!.GetValue<string>();
        Assert.NotEqual(setup.NodeId, active);
        Assert.Equal(active, Assert.Single(flow["rejectTargetNodeIds"]!.AsArray())!.GetValue<string>());
    }

    [Fact]
    public async Task Transfer_notifies_the_new_reviewer_of_both_the_handover_and_the_pending_step()
    {
        var setup = await CreateFlow();
        using var client = UserClient(setup.Approver);
        var revision = await ReadFlowRevision(client, setup.FlowId);
        var result = await Execute(client, $$"""
            mutation {
              transferApprovalFlowNode(nodeId: "{{setup.NodeId}}", userId: "{{setup.CreatorId}}", revision: "{{revision}}") { id }
            }
            """);
        Assert.Null(result["errors"]);

        using var scope = RootService.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var ids = reader.Query<MessageDistribution>().Where(x => x.ToUserId == setup.CreatorId).Select(x => x.MessageId).ToArray();
        var notices = reader.Query<Message>().Where(x => ids.Contains(x.Id)).ToList();
        Assert.Equal(2, notices.Count);
        Assert.Single(notices, x => x.Title.Contains($"已由 {setup.Approver} 移交给您"));
        Assert.Single(notices, x => x.Title.Contains("需要您进行审批"));
        Assert.All(notices, x =>
        {
            Assert.Equal(setup.FlowId, x.Meta?["ApprovalFlowId"]?.GetValue<string>());
            Assert.Equal(MessageSeverityType.Warn, x.Severity);
            Assert.Equal(setup.CreatorId, Assert.Single(x.ToUserIds));
        });
    }

    [Fact]
    public async Task Only_effective_reviewers_repeat_after_reassignment_and_two_rejections()
    {
        var first = await CreateUser();
        var next = await CreateUser();
        using var seed = RootService.CreateScope();
        var work = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var firstId = work.Query<IUser>().Single(x => x.Username == first).Id;
        var nextId = work.Query<IUser>().Single(x => x.Username == next).Id;
        using var actor = seed.ServiceProvider.GetRequiredService<ICurrentUser>().Change(firstId);
        var flow = work.Create(new CreateApprovalFlowRequest
        {
            Name = "Repeat", Nodes = [
                new() { Name = "A", AuditUserId = firstId },
                new() { Name = "B", AuditUserId = nextId, Index = 1 }]
        });
        await flow.Start();
        await work.SaveChanges();
        var original = flow.ActiveNode!.Id;
        await flow.ActiveNode.Transfer(nextId, flow.Revision);
        await work.SaveChanges();
        using var reviewer = seed.ServiceProvider.GetRequiredService<ICurrentUser>().Change(nextId);
        for (var round = 0; round < 2; round++)
        {
            var current = flow.ActiveNode!;
            Assert.Equal("A", current.Name);
            Assert.Equal(nextId, current.AuditUserId);
            Assert.Equal([current.Id], flow.RejectTargetNodeIds);
            await current.Approve(new() { NodeId = current.Id, Revision = flow.Revision, Message = "ok" });
            await work.SaveChanges();
            var last = flow.ActiveNode!;
            Assert.Equal("B", last.Name);
            Assert.Equal([current.Id, last.Id], flow.RejectTargetNodeIds);
            await Assert.ThrowsAsync<UserFriendlyException>(() => last.BulkReject("old", original, flow.Revision));
            await last.BulkReject("repeat", current.Id, flow.Revision);
            await work.SaveChanges();
            Assert.False(last.CanEditForm);
            original = current.Id;
        }
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlow>().Single(x => x.Id == flow.Id);
        Assert.Equal(7, saved.Nodes.Count());
        Assert.Equal(2, saved.Nodes.ToList().Count(n => n.IsEffective));
        using var client = UserClient(next);
        var response = await Execute(client, $$"""
            query { approvalFlowById(id: "{{flow.Id}}") { nodes { name isEffective } } }
            """);
        Assert.Null(response["errors"]);
        var visible = response["data"]!["approvalFlowById"]!["nodes"]!.AsArray()
            .Where(n => n!["isEffective"]!.GetValue<bool>()).Select(n => n!["name"]!.GetValue<string>());
        Assert.Equal(["A", "B"], visible);
        Assert.Equal([saved.ActiveNode!.Id], saved.RejectTargetNodeIds);
        Assert.Equal(nextId, saved.ActiveNode.AuditUserId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reassigning_the_active_reviewer_preserves_the_original_view(bool consulting)
    {
        var setup = await CreateFlow(consulting: consulting, withDraft: true);
        using var approver = UserClient(setup.Approver);
        var viewed = await Execute(approver, $"mutation {{ markApprovalFlowNodeViewed(nodeId: \"{setup.NodeId}\") }}");
        Assert.Null(viewed["errors"]);
        using var creator = UserClient(setup.Creator);
        var revision = await ReadFlowRevision(creator, setup.FlowId);
        var result = await Execute(creator, EditFlow, EditFlowVariables(setup with { ApproverId = setup.CreatorId }, revision));
        Assert.Equal(consulting, result["errors"] != null);
        using var read = RootService.CreateScope();
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var actor = read.ServiceProvider.GetRequiredService<ICurrentUser>().Change(setup.ApproverId);
        var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        var original = flow.Nodes.Single(x => x.Id == setup.NodeId);
        Assert.Equal(setup.ApproverId, original.AuditUserId);
        Assert.True(original.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Viewed));
        if (consulting)
        {
            Assert.Single(flow.Nodes);
            Assert.Equal(revision, flow.Revision);
            return;
        }
        Assert.True(original.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Transferred));
        Assert.False(original.CanEditForm);
        Assert.Throws<UserFriendlyException>(() => original.SaveForm(flow.Revision, []));
        Assert.Equal(2, flow.Nodes.Count());
        Assert.Equal(setup.CreatorId, flow.ActiveNode!.AuditUserId);
        Assert.Equal(ApprovalFlowNodeStatus.Started, flow.ActiveNode.NodeStatus);
        Assert.Equal(original.FormValues.Single().Values, flow.ActiveNode.FormValues.Single().Values);
        Assert.Contains(work.Query<Message>().ToList(),
            m => m.Title.Contains(flow.Name) && m.Title.Contains("需要您进行审批") && m.ToUserIds.Contains(setup.CreatorId));
    }
}
