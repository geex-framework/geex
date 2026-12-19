using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HotChocolate;

namespace Geex.Extensions.ApprovalFlows;

public interface IHasApproveMutation
{
    Task<bool> Submit(string[] ids, string? remark);
    Task<bool> Approve(string[] ids, string? remark);
    Task<bool> UnSubmit(string[] ids, string? remark);
    Task<bool> UnApprove(string[] ids, string? remark);
}
public interface IHasApproveMutation<T> : IHasApproveMutation where T : IApproveEntity
{
    Task<bool> IHasApproveMutation.Submit(string[] ids, string? remark) => this.Submit(ids, remark);
    Task<bool> IHasApproveMutation.Approve(string[] ids, string? remark) => this.Approve(ids, remark);
    Task<bool> IHasApproveMutation.UnSubmit(string[] ids, string? remark) => this.UnSubmit(ids, remark);
    Task<bool> IHasApproveMutation.UnApprove(string[] ids, string? remark) => this.UnApprove(ids, remark);

    async Task<bool> Submit(string[] ids, string? remark, [Service] IUnitOfWork uow = default)
    {
        await MutateApproveEntities(uow, ids, DirectApprovalAction.Submit, entity => entity.Submit<T>(remark));
        return true;
    }

    async Task<bool> Approve(string[] ids, string? remark, [Service] IUnitOfWork uow = default)
    {
        await MutateApproveEntities(uow, ids, DirectApprovalAction.Approve, entity => entity.Approve<T>(remark));
        return true;
    }
    async Task<bool> UnSubmit(string[] ids, string? remark, [Service] IUnitOfWork uow = default)
    {
        await MutateApproveEntities(uow, ids, DirectApprovalAction.UnSubmit, entity => entity.UnSubmit<T>(remark));
        return true;
    }

    async Task<bool> UnApprove(string[] ids, string? remark, [Service] IUnitOfWork uow = default)
    {
        await MutateApproveEntities(uow, ids, DirectApprovalAction.UnApprove, entity => entity.UnApprove<T>(remark));
        return true;
    }

    protected void ValidateDirectApproval(IUnitOfWork work, IReadOnlyList<T> entities) { }

    private async Task MutateApproveEntities(IUnitOfWork? uow, string[] ids, DirectApprovalAction action, Func<T, Task> mutate)
    {
        if (uow == null) throw new ArgumentNullException(nameof(uow));
        if (ids is not { Length: > 0 } || ids.Any(string.IsNullOrWhiteSpace))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择要办理的记录.");
        var entities = uow.Query<T>().Where(x => ids.Contains(x.Id)).ToList();
        if (entities.Count != ids.Distinct(StringComparer.Ordinal).Count())
            throw new BusinessException(GeexExceptionType.NotFound);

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
