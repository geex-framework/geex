using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Messaging.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Entities.Exceptions;

namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    [Fact]
    public async Task Review_only_the_creator_can_edit_a_new_flow()
    {
        var setup = await CreateFlow();
        foreach (var user in new[] { setup.Creator, setup.Approver })
        {
            using var client = UserClient(user);
            var result = await Execute(client, $$"""
                query { approvalFlowById(id: "{{setup.FlowId}}") { canEdit canEditForm } }
                """);
            Assert.Null(result["errors"]);
            var view = result["data"]!["approvalFlowById"]!;
            Assert.Equal(user == setup.Creator, view["canEdit"]!.GetValue<bool>());
            Assert.Equal(user == setup.Creator, view["canEditForm"]!.GetValue<bool>());
        }
    }

    [Fact]
    public async Task Review_cannot_apply_old_assignments_after_a_same_length_template_reorder()
    {
        var username = await CreateUser();
        var other = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var owner = work.Query<IUser>().Single(x => x.Username == username).Id;
        var reviewer = work.Query<IUser>().Single(x => x.Username == other).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(owner);
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Reorder " + ObjectId.GenerateNewId(),
            ApprovalFlowNodeTemplates = [new() { Name = "Office" }, new() { Name = "Finance" }]
        });
        await work.SaveChanges();
        var first = template.Nodes[0].Id;
        var second = template.Nodes[1].Id;
        var draft = new CreateApprovalFlowRequest
        {
            TemplateId = template.Id, TemplateRevision = template.Revision, Name = template.Name,
            Nodes = [new() { Id = first, AuditUserId = owner }, new() { Id = second, AuditUserId = reviewer }]
        };
        template.Edit(new EditApprovalFlowTemplateRequest
        {
            Id = template.Id, Revision = template.Revision, Name = template.Name,
            ApprovalFlowNodeTemplates = [new() { Id = second, Name = "Finance" }, new() { Id = first, Name = "Office" }]
        });
        await work.SaveChanges();
        Assert.Throws<RevisionConflictException>(() => work.Create(draft));
        Assert.Throws<RevisionConflictException>(() => template.Edit(new EditApprovalFlowTemplateRequest
        {
            Id = template.Id, Revision = draft.TemplateRevision!, Name = "Stale edit",
            ApprovalFlowNodeTemplates = [new() { Name = "Unexpected" }]
        }));
        draft.TemplateRevision = template.Revision;
        Assert.Throws<Volo.Abp.UserFriendlyException>(() => work.Create(draft));
        Assert.Equal("Finance", template.Nodes[0].Name);
        await work.SaveChanges();
        using var read = RootService.CreateScope();
        Assert.False(read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlow>().Any(x => x.TemplateId == template.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Creator_approving_an_intermediate_node_receives_progress_once(bool alsoCopied)
    {
        var creator = await CreateUser();
        var reviewer = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var owner = work.Query<IUser>().Single(x => x.Username == creator).Id;
        var next = work.Query<IUser>().Single(x => x.Username == reviewer).Id;
        var name = "Self review " + ObjectId.GenerateNewId();
        using var client = UserClient(creator);
        var id = CreatedFlowId(await Execute(client, SubmitStandalone, new
        {
            request = new
            {
                requestNo = Guid.NewGuid().ToString(), name,
                nodes = new[]
                {
                    new { name = "Office", auditUserId = owner, carbonCopyUserIds = alsoCopied ? new[] { owner } : Array.Empty<string>() },
                    new { name = "Finance", auditUserId = next, carbonCopyUserIds = Array.Empty<string>() }
                }
            }
        }));
        var detail = await Execute(client,
            "query($id: String!) { approvalFlowById(id: $id) { revision activeNode { id canOperate } } }", new { id });
        Assert.Null(detail["errors"]);
        var flow = detail["data"]!["approvalFlowById"]!;
        Assert.True(flow["activeNode"]!["canOperate"]!.GetValue<bool>());
        var nodeId = flow["activeNode"]!["id"]!.GetValue<string>();
        var revision = flow["revision"]!.GetValue<string>();
        var result = await Execute(client, ApproveNode, new { request = new { nodeId, revision, message = "OK" } });
        Assert.Null(result["errors"]);
        Assert.Equal(nodeId, result["data"]!["approveApprovalFlowNode"]!["id"]!.GetValue<string>());

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var messages = saved.Query<Message>().Where(m => m.Title.Contains(name)).ToList();
        var pending = Assert.Single(messages, m => m.Title.Contains("需要您进行审批") && m.ToUserIds.Contains(next));
        Assert.Equal(next, Assert.Single(saved.Query<MessageDistribution>().Where(d => d.MessageId == pending.Id)).ToUserId);
        var progress = Assert.Single(messages, m => m.Title.Contains("办理中"));
        Assert.Contains("Office", progress.Title);
        Assert.Equal(owner, Assert.Single(saved.Query<MessageDistribution>().Where(d => d.MessageId == progress.Id)).ToUserId);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(2, false)]
    public async Task Review_notifications_follow_the_actual_decision_and_recipients(int length, bool reject)
    {
        var creator = await CreateUser();
        var reviewer = await CreateUser();
        var copy = await CreateUser();
        var lastCopy = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        string UserId(string username) => work.Query<IUser>().Single(x => x.Username == username).Id;
        var owner = UserId(creator);
        var actorId = UserId(reviewer);
        var copyId = UserId(copy);
        var lastCopyId = UserId(lastCopy);
        var current = ScopedService.GetRequiredService<ICurrentUser>();
        using var actor = current.Change(owner);
        var name = "Notify " + ObjectId.GenerateNewId();
        var flow = work.Create(new CreateApprovalFlowRequest
        {
            Name = name, Nodes = Enumerable.Range(0, length).Select(index => new ApprovalFlowNodeData
            {
                Name = $"Step{index}", Index = index, AuditUserId = actorId,
                CarbonCopyUserIds = index == length - 1 ? [lastCopyId, owner, actorId] : [copyId, owner]
            }).ToList()
        });
        await flow.Start();
        await work.SaveChanges();
        var target = flow.ActiveNode!.Id;
        using var auditor = current.Change(actorId);
        for (var i = 0; i < length; i++)
        {
            var node = flow.ActiveNode!;
            if (i == length - 1 && reject) await node.BulkReject("incorrect", target, flow.Revision);
            else await node.Approve(new() { NodeId = node.Id, Revision = flow.Revision, Message = "ok" });
            await work.SaveChanges();
        }

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var all = saved.Query<Message>().ToList().Where(m => m.Title.Contains(name)).ToList();
        var decisions = all.Where(m => !m.Title.Contains("需要您进行审批")).ToList();
        if (reject)
        {
            var result = Assert.Single(decisions, m => m.Title.Contains("驳回"));
            string[] expected = length > 1 ? [owner, copyId, lastCopyId] : [owner, lastCopyId];
            Assert.Equal(expected.Order(), result.ToUserIds.Order());
            Assert.Equal(length + 1, all.Count(m => m.Title.Contains("需要您进行审批") && m.ToUserIds.Contains(actorId)));
        }
        else
        {
            var result = Assert.Single(decisions, m => m.Title.Contains("审批完成"));
            Assert.Equal(new[] { owner, lastCopyId }.Order(), result.ToUserIds.Order());
        }
        Assert.Equal(length, decisions.Count);
        for (var i = 0; i < length - 1; i++)
        {
            var progress = Assert.Single(decisions, m => m.Title.Contains($"Step{i}") && m.Title.Contains("办理中"));
            Assert.Equal(new[] { owner, copyId }.Order(), progress.ToUserIds.Order());
        }
    }
}
