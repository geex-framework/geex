using System.Threading;
using System.Threading.Tasks;
using MongoDB.Entities;

namespace Geex.Extensions.ApprovalFlows;

/// <summary>Field selectors for configuring the generated GraphQL actions.</summary>
public interface IApprovalMutationFields
{
    Task<bool> Submit(RevisionTarget[] targets, string? remark);
    Task<bool> Approve(RevisionTarget[] targets, string? remark);
    Task<bool> UnSubmit(RevisionTarget[] targets, string? remark);
    Task<bool> UnApprove(RevisionTarget[] targets, string? remark);
}

public interface IHasApproveMutation
{
    internal Task<bool> ExecuteAsync(IUnitOfWork work, DirectApprovalAction action,
        RevisionTarget[] targets, string? remark, CancellationToken cancellationToken);
}

public interface IHasApproveMutation<T> : IHasApproveMutation where T : class, IApproveEntity, IRevisioned
{
    Task<bool> IHasApproveMutation.ExecuteAsync(IUnitOfWork work, DirectApprovalAction action,
        RevisionTarget[] targets, string? remark, CancellationToken cancellationToken)
        => DirectApprovalExtensions.ApplyAsync<T>(work, action, targets, remark, cancellationToken);
}
