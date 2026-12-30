using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Tests.FeatureTests;

public sealed partial class ApprovalFlowLifecycleTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Associated_hook_observes_one_transactional_transition(bool approve, bool fail)
    {
        var setup = await CreateFlow(associated: true);
        var expectedFlow = approve ? ApprovalFlowStatus.Finished : ApprovalFlowStatus.Closed;
        var expectedEntity = approve ? ApproveStatus.Approved : ApproveStatus.Default;
        var observed = new List<(ApprovalFlowStatus Hook, ApprovalFlowStatus Flow, ApproveStatus Entity, bool InTransaction)>();
        using (var scope = RootService.CreateScope())
        {
            using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(setup.ApproverId);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var flow = work.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
            var entity = Assert.IsType<LifecycleApprovalEntity>(flow.AssociatedEntity.Value);
            entity.ObserveTransition = status =>
            {
                var inTransaction = work.DbContext.Session.IsInTransaction;
                Assert.True(inTransaction);
                // CloseAsync assigns the in-memory flow status after the hook returns.
                observed.Add((status, flow.Status, entity.ApproveStatus, inTransaction));
                if (fail) throw new InvalidOperationException("Rejected by business rule");
            };
            Task Complete() => approve
                ? flow.ActiveNode!.Approve(new() { NodeId = setup.NodeId, Message = "OK", Revision = flow.Revision })
                : flow.CloseAsync(setup.NodeId, flow.Revision);
            if (fail)
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(Complete);
                Assert.Equal("Rejected by business rule", error.Message);
                await Assert.ThrowsAsync<InvalidOperationException>(() => work.SaveChanges());
            }
            else
            {
                await Complete();
                await work.SaveChanges();
            }
        }

        var transition = Assert.Single(observed);
        Assert.Equal((expectedFlow, expectedEntity), (transition.Hook, transition.Entity));
        using var read = RootService.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var visible = db.DbContext.DisableAllDataFilters();
        var stored = db.Query<ApprovalFlow>().Single(x => x.Id == setup.FlowId);
        Assert.Equal(fail ? ApprovalFlowStatus.Processing : expectedFlow, stored.Status);
        if (fail) Assert.Equal(setup.NodeId, stored.ActiveNode!.Id);
        var storedEntity = db.Query<LifecycleApprovalEntity>().Single(x => x.Id == setup.EntityId);
        Assert.Equal(fail ? ApproveStatus.Submitted : expectedEntity, storedEntity.ApproveStatus);
        await TestExtensions.WriteBusinessEvidence(nameof(Associated_hook_observes_one_transactional_transition), new
        {
            approve, fail, setup.FlowId, setup.EntityId, setup.NodeId, transition.InTransaction,
            hook = transition.Hook.ToString(), flowAtHook = transition.Flow.ToString(), entityAtHook = transition.Entity.ToString(),
            persistedFlow = stored.Status.ToString(), persistedEntity = storedEntity.ApproveStatus.ToString()
        });
    }
}

public class AssociatedCallbackTests
{
    private sealed class Extension() : ApprovalFlowAssociatedEntityType("CallbackProbe", typeof(LifecycleApprovalEntity))
    {
        public Task Invoke(IApproveEntity entity, bool approve) => approve ? base.OnApprove(entity) : base.OnClose(entity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Calling_a_base_hook_outside_the_flow_cannot_transition_the_entity(bool approve)
    {
        var entity = new LifecycleApprovalEntity { ApproveStatus = ApproveStatus.Submitted, ApproveRemark = "Reviewed" };
        await new Extension().Invoke(entity, approve);

        Assert.Equal(ApproveStatus.Submitted, entity.ApproveStatus);
        Assert.Equal("Reviewed", entity.ApproveRemark);
    }

    [Fact]
    public void Association_callbacks_are_not_public_commands()
    {
        var type = typeof(ApprovalFlowAssociatedEntityType);
        Assert.Null(type.GetMethod("OnApprove"));
        Assert.Null(type.GetMethod("OnClose"));
    }
}
