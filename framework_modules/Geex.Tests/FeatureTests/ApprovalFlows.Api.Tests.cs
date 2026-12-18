using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Core.EventHandlers;
using Geex.Extensions.ApprovalFlows.Events;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using MediatX;
using Volo.Abp.DependencyInjection;

namespace Geex.Tests.FeatureTests;

public sealed class ApprovalFinishFailure : IEventHandler<ApprovalFlowFinishEvent>, ITransientDependency
{
    public Task Handle(ApprovalFlowFinishEvent eventData, CancellationToken cancellationToken)
        => eventData.ApprovalFlow.Name == nameof(ApprovalFinishFailure)
            ? Task.FromException(new InvalidOperationException(nameof(ApprovalFinishFailure)))
            : Task.CompletedTask;
}

[Collection(nameof(TestsCollection))]
public class ApprovalFlowsApiTests : TestsBase
{
    public ApprovalFlowsApiTests(TestApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task TemplateDeletionRollsBackWhenLaterMutationFails()
    {
        using var setup = RootService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var template = work.Create(new CreateApprovalFlowTemplateRequest
        {
            Name = "退回测试", Description = "删除后出错",
            ApprovalFlowNodeTemplates = [new ApprovalFlowNodeTemplateData { Name = "审核", AuditUserId = GeexConstants.SuperAdminId }]
        });
        await work.SaveChanges();
        using var client = SuperAdminClient;
        var (data, _) = await client.PostGqlRequest("""
            mutation($id: String!) {
              deleteApprovalFlowTemplate(ids: [$id])
              createOrg(request: { code: "", name: "无效" }) { id }
            }
            """, new { id = template.Id }, ignoreError: true);
        data["errors"]!.ToString().ShouldContain("createOrg");
        using (var read = RootService.CreateScope())
            read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlowTemplate>().Any(x => x.Id == template.Id).ShouldBeTrue();

        await client.PostGqlRequest("mutation($id: String!) { deleteApprovalFlowTemplate(ids: [$id]) }", new { id = template.Id });
        using var check = RootService.CreateScope();
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlowTemplate>().Any(x => x.Id == template.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task AssociatedApprovalRollsBackWhenFinishEventFails()
    {
        string flowId;
        string nodeId;
        string entityId;
        using (var setup = ScopedService.CreateScope())
        {
            using var actor = setup.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var entity = work.Attach(new LifecycleApprovalEntity());
            entityId = entity.Id;
            var flow = new ApprovalFlow(new CreateApprovalFlowRequest
            {
                Name = nameof(ApprovalFinishFailure),
                AssociatedEntityId = entity.Id,
                AssociatedEntityType = LifecycleAssociatedEntityType.Lifecycle,
                Nodes = [new ApprovalFlowNodeData { Name = "Review", AuditUserId = GeexConstants.SuperAdminId }],
            }, work);
            await flow.Start();
            await work.SaveChanges();
            flowId = flow.Id;
            nodeId = flow.ActiveNode!.Id;
        }
        using (var scope = ScopedService.CreateScope())
        {
            using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await work.Query<ApprovalFlowNode>().Single(x => x.Id == nodeId).Approve("Approved");
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => work.SaveChanges());
            failure.Message.ShouldBe(nameof(ApprovalFinishFailure));
            await Assert.ThrowsAsync<InvalidOperationException>(() => work.SaveChanges());
        }
        using var check = ScopedService.CreateScope();
        using var auditor = check.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var current = saved.Query<ApprovalFlow>().Single(x => x.Id == flowId);
        current.Status.ShouldBe(ApprovalFlowStatus.Processing);
        current.ActiveNode!.Id.ShouldBe(nodeId);
        saved.Query<LifecycleApprovalEntity>().Single(x => x.Id == entityId).ApproveStatus.ShouldBe(ApproveStatus.Submitted);
        saved.Query<ApprovalFlowNodeLog>().Any(x => x.ApprovalFlowNodeId == nodeId
            && (x.LogType == ApprovalFlowNodeLogType.Approve || x.LogType == ApprovalFlowNodeLogType.FlowFinished)).ShouldBeFalse();
        saved.Query<Message>().Any(x => x.Title.Contains(nameof(ApprovalFinishFailure)) && x.Title.Contains("审批完成")).ShouldBeFalse();
    }

    [Fact]
    public async Task RejectApprovalFlowNodeShouldSendMessagingNotification()
    {
        string creatorId;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.DbContext.DisableDataFilters(typeof(IOrgFilteredEntity), typeof(ITenantFilteredEntity));
            var creator = uow.Create(new CreateUserRequest
            {
                Username = $"creator_{Guid.NewGuid():N}", IsEnable = true, Password = "Password123!"
            });
            creatorId = creator.Id;
            await uow.SaveChanges();
            var currentUser = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
            using var initiator = currentUser.Change(creatorId);
            var flow = new ApprovalFlow(new CreateApprovalFlowRequest
            {
                Name = "reject notify test",
                OrgCode = null,
                Nodes =
                [
                    new ApprovalFlowNodeData
                    {
                        Name = "node1",
                        AuditUserId = GeexConstants.SuperAdminId,
                        Index = 0,
                    },
                ],
            }, uow);
            await uow.SaveChanges();
            var node = flow.Nodes.First();
            using var auditor = currentUser.Change(node.AuditUserId);
            var handler = scope.ServiceProvider.GetRequiredService<ApprovalFlowNodeEventHandler>();
            await handler.Handle(new ApprovalFlowNodeRejectedEvent(node), CancellationToken.None);
            await uow.SaveChanges();
        }

        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var messages = uow.Query<Message>()
                .Where(x => x.Title.Contains("驳回"))
                .ToList();
            messages.ShouldNotBeEmpty();
            var notification = messages.Single(x => x.Title.Contains("reject notify test"));
            notification.ToUserIds.ShouldContain(creatorId);
            notification.ToUserIds.ShouldNotContain(GeexConstants.SuperAdminId);
        }
    }
}
