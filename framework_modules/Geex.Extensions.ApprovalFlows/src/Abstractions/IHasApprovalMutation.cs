using System;
using System.Collections.Generic;
using MongoDB.Entities;
using System.Threading.Tasks;
using HotChocolate;

namespace Geex.Extensions.ApprovalFlows;

public interface IHasApproveMutation
{
    Task<bool> Submit(RevisionTarget[] targets, string? remark);
    Task<bool> Approve(RevisionTarget[] targets, string? remark);
    Task<bool> UnSubmit(RevisionTarget[] targets, string? remark);
    Task<bool> UnApprove(RevisionTarget[] targets, string? remark);
}
public interface IHasApproveMutation<T> : IHasApproveMutation where T : class, IApproveEntity, IRevisioned
{
    Task<bool> IHasApproveMutation.Submit(RevisionTarget[] targets, string? remark) => this.Submit(targets, remark);
    Task<bool> IHasApproveMutation.Approve(RevisionTarget[] targets, string? remark) => this.Approve(targets, remark);
    Task<bool> IHasApproveMutation.UnSubmit(RevisionTarget[] targets, string? remark) => this.UnSubmit(targets, remark);
    Task<bool> IHasApproveMutation.UnApprove(RevisionTarget[] targets, string? remark) => this.UnApprove(targets, remark);

    async Task<bool> Submit(RevisionTarget[] targets, string? remark, [Service] IUnitOfWork uow = default)
    {
        await MutateApproveEntities(uow, targets, DirectApprovalAction.Submit, entity => entity.Submit<T>(remark));
        return true;
    }

    async Task<bool> Approve(RevisionTarget[] targets, string? remark, [Service] IUnitOfWork uow = default)
    {
        await MutateApproveEntities(uow, targets, DirectApprovalAction.Approve, entity => entity.Approve<T>(remark));
        return true;
    }
    async Task<bool> UnSubmit(RevisionTarget[] targets, string? remark, [Service] IUnitOfWork uow = default)
    {
        await MutateApproveEntities(uow, targets, DirectApprovalAction.UnSubmit, entity => entity.UnSubmit<T>(remark));
        return true;
    }

    async Task<bool> UnApprove(RevisionTarget[] targets, string? remark, [Service] IUnitOfWork uow = default)
    {
        await MutateApproveEntities(uow, targets, DirectApprovalAction.UnApprove, entity => entity.UnApprove<T>(remark));
        return true;
    }

    protected void ValidateDirectApproval(IUnitOfWork work, IReadOnlyList<T> entities) { }

    private async Task MutateApproveEntities(IUnitOfWork? uow, RevisionTarget[] targets, DirectApprovalAction action, Func<T, Task> mutate)
    {
        if (uow == null) throw new ArgumentNullException(nameof(uow));
        var entities = uow.LoadReviewed<T>(targets);

        ValidateDirectApproval(uow, entities);
        foreach (var entity in entities) entity.ValidateTransition(action);
        foreach (var entity in entities)
        {
            if (entity is { DbContext: null })
            {
                uow.Attach(entity);
            }

            await mutate(entity);
        }
    }
}
