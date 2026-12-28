using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Core.EventHandlers;
using Geex.Extensions.ApprovalFlows.Events;
using Geex.Extensions.ApprovalFlows.Requests;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;
using Volo.Abp;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class ApprovalFlowsApiTests : TestsBase
{
    public ApprovalFlowsApiTests(TestApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task CreateApprovalFlowInRealHostShouldMaterializeNodesBeforeValidatingUsers()
    {
        var suffix = ObjectId.GenerateNewId().ToString()[..8];
        string creatorId;
        string auditorId;
        string carbonCopyId;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var visibility = uow.DbContext.DisableAllDataFilters();
            creatorId = (await uow.Request(new CreateUserRequest
            {
                Username = "k31_creator_" + suffix, Nickname = "K31发起人", Password = "K31-test-123!", IsEnable = true,
            })).Id;
            auditorId = (await uow.Request(new CreateUserRequest
            {
                Username = "k31_auditor_" + suffix, Nickname = "K31审批人", Password = "K31-test-123!", IsEnable = true,
            })).Id;
            carbonCopyId = (await uow.Request(new CreateUserRequest
            {
                Username = "k31_cc_" + suffix, Nickname = "K31抄送人", Password = "K31-test-123!", IsEnable = true,
            })).Id;
            await uow.SaveChanges();
        }

        string flowId;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var visibility = uow.DbContext.DisableAllDataFilters();
            using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(creatorId);
            // 走正常宿主的工作单元：Nodes 是懒加载的数据库 IQueryable，修复前在第 64 行 Queryable.Append 处崩溃。
            var flow = new ApprovalFlow(new CreateApprovalFlowRequest
            {
                Name = "k31 real host " + suffix,
                Nodes =
                [
                    new ApprovalFlowNodeData { Name = "一审", AuditUserId = auditorId, Index = 0 },
                    new ApprovalFlowNodeData { Name = "二审", AuditUserId = auditorId, CarbonCopyUserIds = [carbonCopyId], Index = 1 },
                ],
            }, uow);
            await uow.SaveChanges();
            flowId = flow.Id;
        }

        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var visibility = uow.DbContext.DisableAllDataFilters();
            using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(creatorId);
            var stored = uow.Query<ApprovalFlow>().FirstOrDefault(x => x.Id == flowId);
            stored.ShouldNotBeNull();
            stored.CreatorUserId.ShouldBe(creatorId);
            stored.Nodes.OrderBy(x => x.Index).Select(x => x.Name).ToArray().ShouldBe(["一审", "二审"]);
            stored.Nodes.SelectMany(x => x.CarbonCopyUserIds).ShouldContain(carbonCopyId);
            var refs = uow.Query<ApprovalFlowUserRef>().Where(x => x.ApprovalFlowId == flowId).ToList();
            refs.ShouldContain(x => x.UserId == creatorId && x.OwnershipType == ApprovalFlowOwnershipType.Create);
            refs.ShouldContain(x => x.UserId == auditorId && x.OwnershipType == ApprovalFlowOwnershipType.Participate);
            refs.ShouldContain(x => x.UserId == carbonCopyId && x.OwnershipType == ApprovalFlowOwnershipType.CarbonCopy);

            var ex = Should.Throw<UserFriendlyException>(() => new ApprovalFlow(new CreateApprovalFlowRequest
            {
                Name = "k31 invalid " + suffix,
                Nodes = [new ApprovalFlowNodeData { Name = "一审", AuditUserId = "000000000000000000000099", Index = 0 }],
            }, uow));
            ex.Message.ShouldContain("不存在或已停用");
        }

        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var visibility = uow.DbContext.DisableAllDataFilters();
            uow.Query<ApprovalFlow>().Count(x => x.Name == "k31 invalid " + suffix).ShouldBe(0);
        }
    }

    [Fact]
    public async Task RejectApprovalFlowNodeShouldSendMessagingNotification()
    {
        var suffix = ObjectId.GenerateNewId().ToString()[..8];
        var flowName = "reject notify " + suffix;
        string creatorId;
        string auditorId;
        string carbonCopyId;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var visibility = uow.DbContext.DisableAllDataFilters();
            creatorId = (await uow.Request(new CreateUserRequest
            {
                Username = "reject_creator_" + suffix, Nickname = "驳回发起人", Password = "K31-test-123!", IsEnable = true,
            })).Id;
            auditorId = (await uow.Request(new CreateUserRequest
            {
                Username = "reject_auditor_" + suffix, Nickname = "驳回审批人", Password = "K31-test-123!", IsEnable = true,
            })).Id;
            carbonCopyId = (await uow.Request(new CreateUserRequest
            {
                Username = "reject_cc_" + suffix, Nickname = "驳回抄送人", Password = "K31-test-123!", IsEnable = true,
            })).Id;
            await uow.SaveChanges();
        }

        ApprovalFlowNode node;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var visibility = uow.DbContext.DisableAllDataFilters();
            using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(creatorId);
            var flow = new ApprovalFlow(new CreateApprovalFlowRequest
            {
                Name = flowName,
                OrgCode = null,
                Nodes =
                [
                    new ApprovalFlowNodeData
                    {
                        Name = "node1",
                        AuditUserId = auditorId,
                        CarbonCopyUserIds = [carbonCopyId],
                        Index = 0,
                    },
                ],
            }, uow);
            await uow.SaveChanges();
            node = flow.Nodes.First();
            var handler = scope.ServiceProvider.GetRequiredService<ApprovalFlowNodeEventHandler>();
            await handler.Handle(new ApprovalFlowNodeRejectedEvent(node), CancellationToken.None);
            await uow.SaveChanges();
        }

        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var visibility = uow.DbContext.DisableAllDataFilters();
            var messages = uow.Query<Message>()
                .Where(x => x.Title == "【工作流】:" + flowName + " 的审批被驳回.")
                .ToList();
            messages.ShouldNotBeEmpty();
            var distributions = uow.Query<MessageDistribution>()
                .Where(x => x.MessageId == messages.First().Id)
                .Select(x => x.ToUserId)
                .ToList();
            distributions.ShouldContain(creatorId);
            distributions.ShouldContain(carbonCopyId);
            distributions.ShouldNotContain(auditorId);
        }
    }
}
