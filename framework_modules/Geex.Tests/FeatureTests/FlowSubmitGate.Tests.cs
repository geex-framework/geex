using System.Security.Claims;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Events;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.MultiTenant;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Tests.FeatureTests;

public interface IFlowSubmitTestEntity : IApproveEntity, IRevisioned;

public class FlowSubmitTestEntity : Entity<FlowSubmitTestEntity>, IFlowSubmitTestEntity, ITenantFilteredEntity, IOrgFilteredEntity
{
    public string Revision { get; set; } = "";
    public ApproveStatus ApproveStatus { get; set; }
    public string? ApproveRemark { get; set; }
    public bool CanSubmit { get; set; } = true;
    public bool Submittable => CanSubmit && ApproveStatus == ApproveStatus.Default;
    public string? TenantCode { get; set; }
    public string? OrgCode { get; set; }
}

[Collection(nameof(TestsCollection))]
public class FlowSubmitGateTests(TestApplicationFactory factory) : TestsBase(factory)
{
    public sealed class DirectRule<T> : IDirectApprovalRule<T> where T : class, IFlowSubmitTestEntity
    {
        public bool Blocked { get; set; }
        public List<(DirectApprovalAction Action, int Count)> ReviewedBatches { get; } = [];

        public void Validate(IUnitOfWork work, DirectApprovalAction action, IReadOnlyList<T> entities)
        {
            ReviewedBatches.Add((action, entities.Count));
            if (Blocked) throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请通过关联流程办理.");
        }
    }

    private static DirectRule<FlowSubmitTestEntity> Rule(IUnitOfWork work) =>
        (DirectRule<FlowSubmitTestEntity>)work.ServiceProvider.GetRequiredService<IDirectApprovalRule<FlowSubmitTestEntity>>();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DirectApprovalHonorsRulesOnBothSidesOfTheMapping(bool useInterface)
    {
        var first = await Seed();
        var second = await Seed();
        var targets = Reviewed(first, second, first);
        using var scope = CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var onClass = Rule(work);
        var onInterface = (DirectRule<IFlowSubmitTestEntity>)work.ServiceProvider
            .GetRequiredService<IDirectApprovalRule<IFlowSubmitTestEntity>>();
        onClass.Blocked = useInterface;
        onInterface.Blocked = !useInterface;
        await Assert.ThrowsAsync<BusinessException>(() => useInterface
            ? work.SubmitAsync<IFlowSubmitTestEntity>(targets)
            : work.SubmitAsync<FlowSubmitTestEntity>(targets));
        Assert.Equal((DirectApprovalAction.Submit, 2), Assert.Single(
            useInterface ? onClass.ReviewedBatches : onInterface.ReviewedBatches));
        Assert.Empty(work.DbContext.DomainEvents);
        await work.SaveChanges();
        var rows = DB.Collection<FlowSubmitTestEntity>().Find(x => x.Id == first || x.Id == second).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, x => Assert.Equal(ApproveStatus.Default, x.ApproveStatus));
    }

    [Fact]
    public async Task InterfaceActionsUseConcreteEventsAndValidateEachContractOncePerBatch()
    {
        var targets = Reviewed(await Seed(), await Seed());
        using var scope = CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await work.SubmitAsync<IFlowSubmitTestEntity>(targets);
        await work.UnSubmitAsync<IFlowSubmitTestEntity>(targets);
        await work.SubmitAsync<IFlowSubmitTestEntity>(targets);
        await work.ApproveAsync<IFlowSubmitTestEntity>(targets);
        await work.UnApproveAsync<IFlowSubmitTestEntity>(targets);
        var events = work.DbContext.DomainEvents;
        Assert.Equal(4, events.OfType<EntitySubmittedEvent<FlowSubmitTestEntity>>().Count());
        Assert.Equal(2, events.OfType<EntityUnSubmittedEvent<FlowSubmitTestEntity>>().Count());
        Assert.Equal(2, events.OfType<EntityApprovedEvent<FlowSubmitTestEntity>>().Count());
        Assert.Equal(2, events.OfType<EntityUnApprovedEvent<FlowSubmitTestEntity>>().Count());
        var expected = new[] { (DirectApprovalAction.Submit, 2), (DirectApprovalAction.UnSubmit, 2),
            (DirectApprovalAction.Submit, 2), (DirectApprovalAction.Approve, 2), (DirectApprovalAction.UnApprove, 2) };
        Assert.Equal(expected, Rule(work).ReviewedBatches);
        Assert.Equal(expected, ((DirectRule<IFlowSubmitTestEntity>)work.ServiceProvider
            .GetRequiredService<IDirectApprovalRule<IFlowSubmitTestEntity>>()).ReviewedBatches);
    }

    [Fact]
    public async Task RejectedOrCancelledSelectionMakesNoChanges()
    {
        var id = await Seed();
        using var scope = CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var target = Reviewed(id).Single();
        await Assert.ThrowsAsync<BusinessException>(() => work.SubmitAsync<FlowSubmitTestEntity>([]));
        await Assert.ThrowsAsync<WriteConflictException>(() =>
            work.SubmitAsync<FlowSubmitTestEntity>([target, target with { Revision = "different" }]));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            work.SubmitAsync<FlowSubmitTestEntity>([target], cancellationToken: new CancellationToken(true)));
        Assert.Empty(work.DbContext.DomainEvents.OfType<EntitySubmittedEvent<FlowSubmitTestEntity>>());
        Assert.Equal(ApproveStatus.Default, work.Query<FlowSubmitTestEntity>().Single(x => x.Id == id).ApproveStatus);
    }

    [Fact]
    public async Task DirectSubmitPersistsStatusRemarkAndOneEventForRepeatedId()
    {
        var id = await Seed();
        const string remark = "提交备注";
        using (var scope = CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await uow.SubmitAsync<FlowSubmitTestEntity>(Reviewed(id, id), remark);
            Assert.Equal((DirectApprovalAction.Submit, 1), Assert.Single(Rule(uow).ReviewedBatches));
            var submitted = Assert.Single(uow.DbContext.DomainEvents.OfType<EntitySubmittedEvent<FlowSubmitTestEntity>>());
            Assert.Equal(id, submitted.Entity.Id);
            Assert.Equal(ApproveStatus.Submitted, submitted.Entity.ApproveStatus);
            Assert.Equal(remark, submitted.Entity.ApproveRemark);
            await uow.SaveChanges();
        }
        var stored = DB.Collection<FlowSubmitTestEntity>().Find(x => x.Id == id).Single();
        Assert.Equal(ApproveStatus.Submitted, stored.ApproveStatus);
        Assert.Equal(remark, stored.ApproveRemark);
    }

    [Fact]
    public async Task DirectSubmitPreservesEntitySubmittableValidation()
    {
        var id = await Seed(canSubmit: false);
        using var scope = CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            uow.SubmitAsync<FlowSubmitTestEntity>(Reviewed(id), "blocked"));
        Assert.Equal(GeexExceptionType.ValidationFailed.Value, error.ExceptionCode);
        Assert.Empty(uow.DbContext.DomainEvents.OfType<EntitySubmittedEvent<FlowSubmitTestEntity>>());
        var stored = DB.Collection<FlowSubmitTestEntity>().Find(x => x.Id == id).Single();
        Assert.Equal(ApproveStatus.Default, stored.ApproveStatus);
        Assert.Null(stored.ApproveRemark);
    }

    [Fact]
    public async Task DirectSubmitRejectsMissingIds()
    {
        using var scope = CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var error = await Assert.ThrowsAsync<WriteConflictException>(() =>
            uow.SubmitAsync<FlowSubmitTestEntity>(Reviewed(ObjectId.GenerateNewId().ToString()), null));
        Assert.Equal(WriteConflictReason.SelectionChanged, error.Reason);
        Assert.Empty(uow.DbContext.DomainEvents.OfType<EntitySubmittedEvent<FlowSubmitTestEntity>>());
    }

    [Fact]
    public async Task DirectSubmitKeepsTenantAndOrganizationFilters()
    {
        var tenantA = "submit-a-" + Guid.NewGuid().ToString("N");
        var tenantB = "submit-b-" + Guid.NewGuid().ToString("N");
        var foreignTenantId = await Seed(tenantB);
        var foreignOrgId = await Seed(tenantA, "other-org-" + Guid.NewGuid().ToString("N"));
        var accessibleId = await Seed(tenantA);
        using (var scope = CreateScope())
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantA);
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var filters = uow.DbContext.DataFilters.ToDictionary(x => x.Key, x => x.Value);
            Assert.Contains(typeof(ITenantFilteredEntity), filters.Keys);
            Assert.Contains(typeof(IOrgFilteredEntity), filters.Keys);
            foreach (var id in new[] { foreignTenantId, foreignOrgId })
            {
                var error = await Assert.ThrowsAsync<WriteConflictException>(() =>
                    uow.SubmitAsync<FlowSubmitTestEntity>(Reviewed(id), null));
                Assert.Equal(WriteConflictReason.SelectionChanged, error.Reason);
            }
            await uow.SubmitAsync<FlowSubmitTestEntity>(Reviewed(accessibleId), "allowed");
            foreach (var entry in filters) Assert.Same(entry.Value, uow.DbContext.DataFilters[entry.Key]);
            await uow.SaveChanges();
        }
        var ids = new[] { foreignTenantId, foreignOrgId, accessibleId };
        var rows = DB.Collection<FlowSubmitTestEntity>()
            .Find(Builders<FlowSubmitTestEntity>.Filter.In(x => x.Id, ids)).ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows.Where(x => x.Id != accessibleId), x => Assert.Equal(ApproveStatus.Default, x.ApproveStatus));
        Assert.Equal(ApproveStatus.Submitted, rows.Single(x => x.Id == accessibleId).ApproveStatus);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("blocked")]
    [InlineData("invalid")]
    [InlineData("invalidApproval")]
    public async Task ValidateEntireBatchBeforeChangingAnyStatus(string reason)
    {
        var first = await Seed();
        var other = reason == "missing" ? ObjectId.GenerateNewId().ToString() : await Seed(canSubmit: reason != "invalid");
        using var scope = CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var entity = work.Query<FlowSubmitTestEntity>().Single(x => x.Id == first);
        var approving = reason == "invalidApproval";
        if (approving) entity.ApproveStatus = ApproveStatus.Submitted;
        Rule(work).Blocked = reason == "blocked";
        Task Apply() => approving
            ? work.ApproveAsync<FlowSubmitTestEntity>(Reviewed(first, other), "批量通过")
            : work.SubmitAsync<FlowSubmitTestEntity>(Reviewed(first, other), "批量上报");
        if (reason == "missing")
        {
            var error = await Assert.ThrowsAsync<WriteConflictException>(Apply);
            Assert.Equal(WriteConflictReason.SelectionChanged, error.Reason);
        }
        else
        {
            await Assert.ThrowsAsync<BusinessException>(Apply);
        }
        Assert.Equal(approving ? ApproveStatus.Submitted : ApproveStatus.Default, entity.ApproveStatus);
        Assert.Null(entity.ApproveRemark);
        Assert.Empty(work.DbContext.DomainEvents.OfType<EntitySubmittedEvent<FlowSubmitTestEntity>>());
        Assert.Empty(work.DbContext.DomainEvents.OfType<EntityApprovedEvent<FlowSubmitTestEntity>>());
    }

    [Fact]
    public async Task ReversalRequiresMatchingStateAndEnqueuesOncePerTransition()
    {
        var id = await Seed();
        using var scope = CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var entity = work.Query<FlowSubmitTestEntity>().Single(x => x.Id == id);
        await Assert.ThrowsAsync<BusinessException>(() => work.UnSubmitAsync<FlowSubmitTestEntity>(Reviewed(id), null));
        await Assert.ThrowsAsync<BusinessException>(() => work.UnApproveAsync<FlowSubmitTestEntity>(Reviewed(id), null));
        await work.SubmitAsync<FlowSubmitTestEntity>(Reviewed(id), null);
        await work.UnSubmitAsync<FlowSubmitTestEntity>(Reviewed(id, id), "撤回");
        Assert.Equal(ApproveStatus.Default, entity.ApproveStatus);
        Assert.Single(work.DbContext.DomainEvents.OfType<EntityUnSubmittedEvent<FlowSubmitTestEntity>>());
        await work.SubmitAsync<FlowSubmitTestEntity>(Reviewed(id), null);
        await work.ApproveAsync<FlowSubmitTestEntity>(Reviewed(id), null);
        await work.UnApproveAsync<FlowSubmitTestEntity>(Reviewed(id, id), "反审批");
        Assert.Equal(ApproveStatus.Default, entity.ApproveStatus);
        Assert.Equal("反审批", entity.ApproveRemark);
        Assert.Single(work.DbContext.DomainEvents.OfType<EntityUnApprovedEvent<FlowSubmitTestEntity>>());
        Assert.Equal(new[] { DirectApprovalAction.Submit, DirectApprovalAction.UnSubmit, DirectApprovalAction.Submit,
            DirectApprovalAction.Approve, DirectApprovalAction.UnApprove },
            Rule(work).ReviewedBatches.TakeLast(5).Select(x => x.Action));
    }

    [Fact]
    public async Task AChangedSecondRowRejectsTheWholeDirectApprovalAndDeletion()
    {
        var first = await Seed();
        var other = await Seed();
        var targets = Reviewed(first, other);
        using (var writer = CreateScope())
        {
            var edit = writer.ServiceProvider.GetRequiredService<IUnitOfWork>();
            edit.Query<FlowSubmitTestEntity>().Single(x => x.Id == other).ApproveRemark = "Updated";
            await edit.SaveChanges();
        }

        using var scope = CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await Assert.ThrowsAsync<WriteConflictException>(() => work.SubmitAsync<FlowSubmitTestEntity>(targets, "Batch"));
        Assert.Empty(work.DbContext.DomainEvents.OfType<EntitySubmittedEvent<FlowSubmitTestEntity>>());
        await Assert.ThrowsAsync<WriteConflictException>(() => work.DeleteReviewedAsync<FlowSubmitTestEntity>(targets));
        await work.SaveChanges();
        var saved = DB.Collection<FlowSubmitTestEntity>().Find(x => x.Id == first || x.Id == other).ToList();
        Assert.Equal(2, saved.Count);
        Assert.All(saved, x => Assert.Equal(ApproveStatus.Default, x.ApproveStatus));
        Assert.Equal("Updated", saved.Single(x => x.Id == other).ApproveRemark);
    }

    private static RevisionTarget[] Reviewed(params string[] ids) => ids.Select(id =>
        new RevisionTarget(id, DB.Collection<FlowSubmitTestEntity>().Find(x => x.Id == id).SingleOrDefault()?.Revision ?? "")).ToArray();

    private async Task<string> Seed(string? tenantCode = null, string? orgCode = null, bool canSubmit = true)
    {
        using var scope = CreateScope();
        using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantCode);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var entity = uow.Attach(new FlowSubmitTestEntity { OrgCode = orgCode, CanSubmit = canSubmit });
        await uow.SaveChanges();
        return entity.Id;
    }

    private IServiceScope CreateScope()
    {
        var scope = ScopedService.CreateScope();
        ((CurrentUser)scope.ServiceProvider.GetRequiredService<ICurrentUser>())._claimsIdentity = new ClaimsIdentity();
        return scope;
    }
}
