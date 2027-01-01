using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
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
    public async Task ParticipantFiltersMatchTheCurrentStepAndCountEachFlowOnceBeforePaging()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var prefix = $"actors{Guid.NewGuid():N}";
        User Create(string suffix) => work.Create(new CreateUserRequest
            { Username = prefix + suffix, Password = "Password123!", IsEnable = true });
        var creator = Create("c");
        var target = Create("a");
        var other = Create("b");
        await work.SaveChanges();
        var current = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        using var actor = current.Change(creator.Id);
        async Task<ApprovalFlow> Start(string name, string first, string second, params string[] copies)
        {
            var flow = new ApprovalFlow(new CreateApprovalFlowRequest
            {
                Name = prefix + name, Nodes = [
                    new ApprovalFlowNodeData { Name = "Review", AuditUserId = first, CarbonCopyUserIds = [.. copies] },
                    new ApprovalFlowNodeData { Name = "Confirm", AuditUserId = second }
                ]
            }, work);
            await flow.Start();
            await work.SaveChanges();
            return flow;
        }
        async Task Advance(ApprovalFlow flow)
        {
            var node = flow.ActiveNode!;
            using var auditor = current.Change(node.AuditUserId);
            await node.Approve(new() { NodeId = node.Id, Revision = flow.Revision, Message = "OK" });
            await work.SaveChanges();
        }
        var first = await Start("1", target.Id, other.Id, target.Id);
        var second = await Start("2", other.Id, target.Id);
        await Advance(second);
        var past = await Start("3", target.Id, other.Id);
        await Advance(past);
        var future = await Start("4", other.Id, target.Id);
        var copied = await Start("5", other.Id, creator.Id, target.Id);
        var unrelated = await Start("6", other.Id, creator.Id);
        var finished = await Start("7", other.Id, target.Id);
        await Advance(finished);
        await Advance(finished);

        using var client = SuperAdminClient;
        var (response, text) = await client.PostGqlRequest("""
            query($id: String!, $creator: String!, $ids: [String!]!) {
              current: approvalFlow(request: { activeAuditUserId: $id, stakeholderUserId: $creator },
                  filter: { id: { in: $ids } }, sort: [{ name: ascend }], skip: 1, take: 1) {
                totalCount items { id }
              }
              involved: approvalFlow(request: { stakeholderUserId: $id }, filter: { id: { in: $ids } },
                  sort: [{ name: ascend }], skip: 4, take: 1) {
                totalCount items { id }
              }
              absent: approvalFlow(request: { activeAuditUserId: "absent" }) { totalCount }
            }
            """, new { id = target.Id, creator = creator.Id,
                ids = new[] { first.Id, second.Id, past.Id, future.Id, copied.Id, unrelated.Id, finished.Id } });
        response["errors"].ShouldBeNull(text);
        var data = response["data"]!;
        data["current"]!["totalCount"]!.GetValue<int>().ShouldBe(2);
        data["current"]!["items"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe(second.Id);
        data["involved"]!["totalCount"]!.GetValue<int>().ShouldBe(6);
        data["involved"]!["items"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe(copied.Id);
        data["absent"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
    }

    [Theory]
    [InlineData("creator")]
    [InlineData("approver")]
    [InlineData("cc")]
    [InlineData("template")]
    [InlineData("empty")]
    [InlineData("valid")]
    public async Task FlowRequiresCurrentTenantMembershipForCreatorAndParticipants(string role)
    {
        var tenant = $"flow_{Guid.NewGuid():N}";
        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var creator = work.Create(new CreateUserRequest { Username = tenant, IsEnable = true, Password = "Password123!" });
        var auditor = work.Create(new CreateUserRequest { Username = tenant + "b", IsEnable = true, Password = "Password123!" });
        await work.SaveChanges();
        var user = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        using var actor = user.Change(role switch { "creator" => GeexConstants.SuperAdminId, "empty" => "", _ => creator.Id });
        if (role == "template")
        {
            // pims 超管跨租户人员豁免：超管可作为任意租户模板节点审批人，不再拒绝。
            _ = new ApprovalFlowTemplate(new CreateApprovalFlowTemplateRequest
            {
                Name = tenant, ApprovalFlowNodeTemplates =
                    [new ApprovalFlowNodeTemplateData { Name = "Review", AuditUserId = GeexConstants.SuperAdminId }]
            }, work);
            return;
        }
        var request = new CreateApprovalFlowRequest
        {
            Name = tenant, Nodes = [new ApprovalFlowNodeData
            {
                Name = "Review",
                AuditUserId = role == "approver" ? GeexConstants.SuperAdminId : auditor.Id,
                CarbonCopyUserIds = role == "cc" ? [GeexConstants.SuperAdminId] : []
            }]
        };
        if (role == "empty")
        {
            // 未登录仍必须拒绝（与超管豁免无关）。
            Should.Throw<Volo.Abp.UserFriendlyException>(() => new ApprovalFlow(request, work));
            return;
        }
        if (role != "valid")
        {
            // pims 超管跨租户人员豁免：cc/approver/creator 场景使用超管账号，按豁免允许创建（V11 为拒绝）。
            _ = new ApprovalFlow(request, work);
            return;
        }

        var flow = new ApprovalFlow(request, work);
        await flow.Start();
        await work.SaveChanges();
        using (user.Change(auditor.Id))
        {
            var node = flow.ActiveNode!;
            await node.Approve(new() { NodeId = node.Id, Revision = flow.Revision, Message = "Approved" });
            await work.SaveChanges();
        }
        using var read = RootService.CreateScope();
        using var sameTenant = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var stored = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlow>().Single(x => x.Id == flow.Id);
        stored.Status.ShouldBe(ApprovalFlowStatus.Finished);
        stored.CreatorUserId.ShouldBe(creator.Id);
    }

    [Fact]
    public async Task SwitchedAdministratorUsesTheSameOrganizationFilter()
    {
        var tenant = $"org_{Guid.NewGuid():N}";
        string id;
        using (var scope = RootService.CreateScope())
        {
            using var active = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var member = work.Create(new CreateUserRequest { Username = tenant, IsEnable = true, Password = "Password123!" });
            await work.SaveChanges();
            using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(member.Id);
            var flow = new ApprovalFlow(new CreateApprovalFlowRequest
            {
                Name = tenant, Nodes = [new ApprovalFlowNodeData { Name = "Review", AuditUserId = member.Id }]
            }, work) { OrgCode = "outside" };
            id = flow.Id;
            await work.SaveChanges();
        }
        using var read = RootService.CreateScope();
        using var sameTenant = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        using var admin = read.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var query = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlow>();
        query.Any(x => x.Id == id).ShouldBeFalse();
    }

    [Fact]
    public async Task ApprovalTemplatesAreScopedToTheTenantAndVisibleOrganizations()
    {
        var tenant = $"flow_{Guid.NewGuid():N}";
        var code = "Review";
        using var setup = RootService.CreateScope();
        using var origin = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var org = work.Attach(new Org(code, "审核部"));
        var owner = work.Create(new CreateUserRequest { Username = tenant, Password = "Password123!", Organizations = [new(org.Id, code)] });
        var peer = work.Create(new CreateUserRequest { Username = tenant + "b", Password = "Password123!" });
        await work.SaveChanges();
        using var writer = setup.ServiceProvider.GetRequiredService<ICurrentUser>().Change(owner.Id);
        SetClaims(setup, tenant, code);
        var shared = work.Create(Definition(null));
        var restricted = work.Create(Definition(code));
        await work.SaveChanges();

        using (var read = RootService.CreateScope())
        using (read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant))
        using (read.ServiceProvider.GetRequiredService<ICurrentUser>().Change(owner.Id))
        {
            SetClaims(read, tenant, code);
            var source = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            source.Query<ApprovalFlowTemplate>().Count(x => x.Name == tenant).ShouldBe(2);
            var mismatch = FromTemplate(restricted.Id);
            mismatch.Organization = new(org.Id, "Other");
            Should.Throw<Volo.Abp.UserFriendlyException>(() => new ApprovalFlow(mismatch, source));
            var flow = new ApprovalFlow(FromTemplate(restricted.Id), source);
            flow.OrgCode.ShouldBe(code);
        }
        using (var other = RootService.CreateScope())
        using (other.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant))
        using (other.ServiceProvider.GetRequiredService<ICurrentUser>().Change(peer.Id))
        {
            SetClaims(other, tenant);
            var source = other.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var visible = source.Query<ApprovalFlowTemplate>().Where(x => x.Name == tenant).Single();
            visible.Id.ShouldBe(shared.Id);
            Should.Throw<Volo.Abp.UserFriendlyException>(() => new ApprovalFlow(FromTemplate(restricted.Id), source));
            Should.Throw<Volo.Abp.UserFriendlyException>(() => new ApprovalFlowTemplate(Definition(code), source));
            Should.Throw<Volo.Abp.UserFriendlyException>(() => visible.Edit(new EditApprovalFlowTemplateRequest
            {
                Id = visible.Id, Revision = visible.Revision, Name = tenant, Organization = new(org.Id, code), ApprovalFlowNodeTemplates = Definition(code).ApprovalFlowNodeTemplates
            }));
            visible.OrgCode.ShouldBeNull();
        }

        using var admin = SuperAdminClient;
        var (pages, _) = await admin.PostGqlRequest("""
            query($name: String!, $id: String!) {
              approvalFlowTemplate(request: {name: $name}) { totalCount }
              approvalFlowTemplateById(id: $id) { id }
            }
            """, new { name = tenant, id = shared.Id });
        pages["errors"].ShouldBeNull();
        // pims 宿主放行全部：超管可见并删除其他租户模板（V11 为不可见、计数为 0、删除报错）。
        pages["data"]!["approvalFlowTemplate"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
        pages["data"]!["approvalFlowTemplateById"].ShouldNotBeNull();
        var (deleted, _) = await admin.PostGqlRequest(
            "mutation($id: String!, $revision: String!) { deleteApprovalFlowTemplate(targets: [{id:$id,revision:$revision}]) }", new { id = shared.Id, revision = shared.Revision }, ignoreError: true);
        deleted["errors"].ShouldBeNull();
        deleted["data"]!["deleteApprovalFlowTemplate"]!.GetValue<bool>().ShouldBeTrue();
        admin.DefaultRequestHeaders.Add("__tenant", tenant);
        var (inside, _) = await admin.PostGqlRequest("""
            query($name: String!) { approvalFlowTemplate(request: {name: $name}) { items { id } } }
            """, new { name = tenant });
        inside["errors"].ShouldBeNull();
        // 上一步超管已删除该模板，租户内查询应为空（V11 为超管删除被拒、模板仍在）。
        inside["data"]!["approvalFlowTemplate"]!["items"]!.AsArray().ShouldBeEmpty();

        CreateApprovalFlowTemplateRequest Definition(string? selected) => new()
        {
            Name = tenant, Organization = selected == null ? null : new(org.Id, selected), Description = "Review",
            ApprovalFlowNodeTemplates = [new ApprovalFlowNodeTemplateData { Name = "Review", AuditUserId = owner.Id }]
        };
        CreateApprovalFlowRequest FromTemplate(string id) => new()
        {
            TemplateId = id, TemplateRevision = restricted.Revision, Name = tenant,
            Nodes = [new ApprovalFlowNodeData { Id = restricted.Nodes.Single().Id, Name = "Review" }]
        };

        static void SetClaims(IServiceScope scope, string tenantCode, params string[] orgs)
        {
            var claims = orgs.Select(org => new System.Security.Claims.Claim(GeexClaimType._Org, org))
                .Append(new System.Security.Claims.Claim(GeexClaimType._Tenant, tenantCode));
            ((CurrentUser)scope.ServiceProvider.GetRequiredService<ICurrentUser>())._claimsIdentity = new(claims, "Test");
        }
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
        var reviewed = template.Revision;
        template.Nodes[0].Name = "另行复核";
        await work.SaveChanges();
        var (stale, _) = await client.PostGqlRequest(
            "mutation($id: String!, $revision: String!) { deleteApprovalFlowTemplate(targets: [{id:$id,revision:$revision}]) }",
            new { id = template.Id, revision = reviewed }, ignoreError: true);
        stale["errors"]![0]!["extensions"]!["code"]!.GetValue<string>().ShouldBe("Conflict");
        var (data, _) = await client.PostGqlRequest("""
            mutation($id: String!, $revision: String!) {
              deleteApprovalFlowTemplate(targets: [{id:$id,revision:$revision}])
              createOrg(request: { code: "", name: "无效" }) { id }
            }
            """, new { id = template.Id, revision = template.Revision }, ignoreError: true);
        data["errors"]!.ToString().ShouldContain("createOrg");
        using (var read = RootService.CreateScope())
            read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ApprovalFlowTemplate>().Any(x => x.Id == template.Id).ShouldBeTrue();

        await client.PostGqlRequest("mutation($id: String!, $revision: String!) { deleteApprovalFlowTemplate(targets: [{id:$id,revision:$revision}]) }", new { id = template.Id, revision = template.Revision });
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
            flow.ActiveNode!.FormFields = [new ApprovalFormField { Key = "reason", Name = "Reason", Required = true }];
            flow.ActiveNode.FormValues = [new ApprovalFormValue { Key = "reason", Values = ["Draft"] }];
            await flow.Start();
            await work.SaveChanges();
            flowId = flow.Id;
            nodeId = flow.ActiveNode!.Id;
        }
        using (var scope = ScopedService.CreateScope())
        {
            using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            List<ApprovalFormValue> values = [new() { Key = "reason", Values = ["Final"] }];
            var node = work.Query<ApprovalFlowNode>().Single(x => x.Id == nodeId);
            await node.Approve(new() { NodeId = node.Id, Revision = node.ApprovalFlow.Value.Revision, Message = "Approved", Values = values });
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
        Assert.Equal("Draft", Assert.Single(Assert.Single(current.ActiveNode.FormValues).Values));
        saved.Query<LifecycleApprovalEntity>().Single(x => x.Id == entityId).ApproveStatus.ShouldBe(ApproveStatus.Submitted);
        saved.Query<ApprovalFlowNodeLog>().Any(x => x.ApprovalFlowNodeId == nodeId
            && (x.LogType == ApprovalFlowNodeLogType.Approve || x.LogType == ApprovalFlowNodeLogType.FlowFinished
                || x.LogType == ApprovalFlowNodeLogType.Edit)).ShouldBeFalse();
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
            await flow.Start();
            await uow.SaveChanges();
            var node = flow.ActiveNode!;
            using var auditor = currentUser.Change(node.AuditUserId);
            await node.BulkReject("review again", node.Id, flow.Revision);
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
