using System.Text.Json.Nodes;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Volo.Abp;

namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    [Fact]
    public async Task Creation_from_the_same_template_preserves_snapshots_roles_and_close_recipients()
    {
        var creator = await CreateUser();
        var approver = await CreateUser();
        var copy = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var creatorId = work.Query<IUser>().Single(x => x.Username == creator).Id;
        var approverId = work.Query<IUser>().Single(x => x.Username == approver).Id;
        var copyId = work.Query<IUser>().Single(x => x.Username == copy).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(creatorId);
        var name = "Template " + ObjectId.GenerateNewId();
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = name, Description = "Travel", Tags = ["Finance"],
            ApprovalFlowNodeTemplates =
            [
                new()
                {
                    Name = "Review", AuditRole = "Reviewer", AuditUserId = approverId, CarbonCopyUserIds = [copyId],
                    FormFields = [new() { Key = "note", Name = "Note", Required = true }]
                },
                new() { Name = "Confirm", AuditUserId = approverId, CarbonCopyUserIds = [copyId, creatorId] }
            ]
        });
        await work.SaveChanges();

        var direct = work.Create(template);
        var requested = work.Create(new CreateApprovalFlowRequest
        {
            TemplateId = template.Id, TemplateRevision = template.Revision, Name = name, Description = "Travel", Nodes = template.Nodes.Select(node => new ApprovalFlowNodeData { Id = node.Id }).ToList()
        });
        var flows = new[] { direct, requested };
        foreach (var flow in flows) await flow.Start();
        await work.SaveChanges();

        using var client = UserClient(approver);
        foreach (var flow in flows)
        {
            var response = await Execute(client,
                $"mutation {{ closeApprovalFlow(nodeId: \"{flow.ActiveNode!.Id}\", revision: \"{flow.Revision}\") }}");
            Assert.Null(response["errors"]);
            Assert.True(response["data"]!["closeApprovalFlow"]!.GetValue<bool>());
        }

        using var read = RootService.CreateScope();
        var persisted = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var closed = persisted.Query<Message>().Where(x => x.Title.Contains("已关闭并归档")).ToList();
        foreach (var id in flows.Select(x => x.Id))
        {
            var flow = persisted.Query<ApprovalFlow>().Single(x => x.Id == id);
            Assert.Equal(ApprovalFlowStatus.Closed, flow.Status);
            Assert.Equal(template.Id, flow.TemplateId);
            Assert.Equal(name, flow.TemplateName);
            Assert.Equal("Travel", flow.Description);
            Assert.Equal("Finance", Assert.Single(flow.Tags));
            var nodes = flow.Nodes.ToList();
            Assert.Equal(["Review", "Confirm"], nodes.Select(n => n.Name));
            Assert.Equal([0, 1], nodes.Select(n => n.Index));
            Assert.All(nodes, n =>
            {
                Assert.True(n.IsFromTemplate);
                Assert.Equal(approverId, n.AuditUserId);
            });
            Assert.Equal("Reviewer", nodes[0].AuditRole);
            Assert.Equal("note", Assert.Single(nodes[0].FormFields).Key);
            Assert.Equal([copyId, creatorId], nodes[1].CarbonCopyUserIds);
            var message = Assert.Single(closed, m => m.Meta?["ApprovalFlowId"]?.GetValue<string>() == id);
            Assert.Equal(new[] { creatorId, approverId, copyId }.Order(), message.ToUserIds.Order());
            var roles = flow.Stakeholders.ToList();
            Assert.Equal(4, roles.Count);
            Assert.Contains(roles, x => x.UserId == creatorId && x.OwnershipType == ApprovalFlowOwnershipType.Create);
            Assert.Contains(roles, x => x.UserId == approverId && x.OwnershipType == ApprovalFlowOwnershipType.Participate);
            Assert.Contains(roles, x => x.UserId == copyId && x.OwnershipType == ApprovalFlowOwnershipType.CarbonCopy);
            Assert.Contains(roles, x => x.UserId == creatorId && x.OwnershipType == ApprovalFlowOwnershipType.CarbonCopy);
        }
    }

    [Theory]
    [InlineData(true, 0, null)]
    [InlineData(true, 1, "")]
    [InlineData(true, 1, "  ")]
    [InlineData(false, 1, null)]
    [InlineData(false, 1, "  ")]
    public async Task Creation_rejects_missing_final_approvers_without_leaving_partial_entities(
        bool direct, int index, string? missing)
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var name = "Incomplete " + ObjectId.GenerateNewId();
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = name,
            ApprovalFlowNodeTemplates =
            [
                new() { Name = name, AuditUserId = index == 0 ? missing : GeexConstants.SuperAdminId },
                new() { Name = name, AuditUserId = index == 1 ? missing : GeexConstants.SuperAdminId }
            ]
        });
        await work.SaveChanges();
        var error = Assert.Throws<UserFriendlyException>(() => direct
            ? work.Create(template)
            : work.Create(new CreateApprovalFlowRequest { Name = name, TemplateId = template.Id, TemplateRevision = template.Revision, Nodes = template.Nodes.Select(node => new ApprovalFlowNodeData { Id = node.Id }).ToList() }));
        // 调用方捕获业务异常后仍可提交工作单元中的其他变更.
        await work.SaveChanges();
        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Assert.True(check.Query<ApprovalFlowTemplate>().Any(x => x.Id == template.Id));
        Assert.False(check.Query<ApprovalFlow>().Any(x => x.TemplateId == template.Id));
        Assert.False(check.Query<ApprovalFlowNode>().Any(x => x.Name == name));
        Assert.Contains("审批人", error.Message);
    }

    [Fact]
    public void Creation_rejects_blank_approvers_for_custom_flows_and_standalone_nodes()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var node = new ApprovalFlowNodeData { Name = "Review", AuditUserId = "  " };
        var template = new ApprovalFlowNodeTemplate(new ApprovalFlowNodeTemplateData { Name = "Review" }, 0);
        var request = new CreateApprovalFlowRequest { Name = "Custom", Nodes = [node] };
        Assert.Contains("审批人", Assert.Throws<UserFriendlyException>(() => work.Create(request)).Message);
        Assert.Contains("审批人", Assert.Throws<UserFriendlyException>(() => work.Create(node)).Message);
        Assert.Contains("审批人", Assert.Throws<UserFriendlyException>(() => work.Create(template)).Message);
    }

    [Fact]
    public async Task Creation_submits_the_associated_entity_only_after_retry_with_all_approvers()
    {
        var username = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var userId = work.Query<IUser>().Single(x => x.Username == username).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(userId);
        var entity = work.Attach(new LifecycleApprovalEntity());
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Retry " + ObjectId.GenerateNewId(),
            ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditUserId = userId }, new() { Name = "Confirm" }]
        });
        await work.SaveChanges();
        using var client = UserClient(username);
        Task<JsonNode> Submit(string? approver) => Execute(client,
            "mutation($request: CreateApprovalFlowRequest!) { createApprovalFlow(request: $request) { id } }",
            new { request = new
            {
                name = template.Name, templateId = template.Id, templateRevision = template.Revision, associatedEntityType = "Lifecycle", associatedEntityId = entity.Id,
                nodes = new[] { new { id = template.Nodes[0].Id, auditUserId = (string?)" " }, new { id = template.Nodes[1].Id, auditUserId = approver } }
            } });

        var rejected = await Submit(null);
        var error = Assert.Single(rejected["errors"]!.AsArray())!;
        Assert.Equal(Geex.Validation.ValidateRule.ValidationErrorCode, error["extensions"]!["code"]!.GetValue<string>());
        Assert.Equal("请确定各节点审批人.", error["message"]!.GetValue<string>());
        using (var before = RootService.CreateScope())
        {
            var saved = before.ServiceProvider.GetRequiredService<IUnitOfWork>();
            Assert.False(saved.Query<ApprovalFlow>().Any(x => x.TemplateId == template.Id));
            Assert.Equal(ApproveStatus.Default, saved.Query<LifecycleApprovalEntity>().Single(x => x.Id == entity.Id).ApproveStatus);
        }

        var accepted = await Submit(GeexConstants.SuperAdminId);
        Assert.Null(accepted["errors"]);
        var id = accepted["data"]!["createApprovalFlow"]!["id"]!.GetValue<string>();
        using var after = RootService.CreateScope();
        var persisted = after.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var flow = persisted.Query<ApprovalFlow>().Single(x => x.TemplateId == template.Id);
        Assert.Equal(id, flow.Id);
        Assert.True(flow.ActiveNode!.NodeStatus.HasFlag(ApprovalFlowNodeStatus.Started));
        Assert.Equal([userId, GeexConstants.SuperAdminId], flow.Nodes.ToList().Select(x => x.AuditUserId));
        Assert.Equal(ApproveStatus.Submitted, persisted.Query<LifecycleApprovalEntity>().Single(x => x.Id == entity.Id).ApproveStatus);
    }

    [Fact]
    public async Task Creation_uses_supplied_approvers_and_form_values_without_mutating_inputs()
    {
        var original = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var originalId = work.Query<IUser>().Single(x => x.Username == original).Id;
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Form " + ObjectId.GenerateNewId(),
            FormFields = [new() { Key = "reason", Name = "Reason", Required = true }],
            ApprovalFlowNodeTemplates =
            [
                new() { Name = "Assign" },
                new() { Name = "Override", AuditUserId = originalId }
            ]
        });
        await work.SaveChanges();
        Assert.Contains("流程表单", Assert.Throws<UserFriendlyException>(() => work.Create(template)).Message);
        var request = new CreateApprovalFlowRequest
        {
            Name = "Custom", TemplateId = template.Id, TemplateRevision = template.Revision, FormValues = [new() { Key = "reason", Values = ["Travel"] }],
            Nodes = template.Nodes.Select(node => new ApprovalFlowNodeData { Id = node.Id, AuditUserId = GeexConstants.SuperAdminId }).ToList()
        };
        var flow = work.Create(request);
        Assert.All(request.Nodes, n =>
        {
            Assert.Null(n.ApprovalFlowId);
            Assert.Null(n.Name);
        });
        Assert.Null(template.Nodes[0].AuditUserId);
        Assert.Equal(originalId, template.Nodes[1].AuditUserId);
        request.FormValues[0].Values.Clear();
        await work.SaveChanges();

        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlow>().Single(x => x.Id == flow.Id);
        Assert.Equal("Custom", saved.Name);
        Assert.Equal("Travel", Assert.Single(Assert.Single(saved.FormValues).Values));
        Assert.Equal(["Assign", "Override"], saved.Nodes.Select(n => n.Name).ToList());
        Assert.All(saved.Nodes, n => Assert.Equal(GeexConstants.SuperAdminId, n.AuditUserId));
        var participants = saved.Stakeholders.Where(x => x.OwnershipType == ApprovalFlowOwnershipType.Participate).ToList();
        Assert.Equal(GeexConstants.SuperAdminId, Assert.Single(participants).UserId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Creation_rechecks_template_visibility_and_disabled_approvers(bool direct)
    {
        var approver = await CreateUser();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var user = work.Query<User>().Single(x => x.Username == approver);
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "Restricted " + ObjectId.GenerateNewId(),
            ApprovalFlowNodeTemplates = [new() { Name = "Review", AuditUserId = user.Id }]
        });
        await work.SaveChanges();
        ApprovalFlow Create(IUnitOfWork current) => direct ? current.Create(template)
            : current.Create(new CreateApprovalFlowRequest { Name = template.Name, TemplateId = template.Id, TemplateRevision = template.Revision, Nodes = template.Nodes.Select(node => new ApprovalFlowNodeData { Id = node.Id }).ToList() });
        using (var other = RootService.CreateScope())
        using (other.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("other_" + ObjectId.GenerateNewId()))
        using (other.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId))
        {
            var foreign = other.ServiceProvider.GetRequiredService<IUnitOfWork>();
            Assert.Contains("模板不存在或无权访问", Assert.Throws<UserFriendlyException>(() => Create(foreign)).Message);
        }
        user.IsEnable = false;
        await work.SaveChanges();
        Assert.Contains("启用账号", Assert.Throws<UserFriendlyException>(() => Create(work)).Message);
        await work.SaveChanges();
        using var read = RootService.CreateScope();
        Assert.False(read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlow>().Any(x => x.TemplateId == template.Id));
    }
}
