using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.ApprovalFlows;

/// <summary>Validate the entire selection without changing tracked state or raising events.</summary>
public interface IDirectApprovalRule<T> where T : class, IApproveEntity, IRevisioned
{
    void Validate(IUnitOfWork work, DirectApprovalAction action, IReadOnlyList<T> entities);
}

/// <summary>Apply a reviewed direct approval in the caller's unit of work. The caller authorizes and commits.</summary>
public static class DirectApprovalExtensions
{
    public static Task<bool> SubmitAsync<T>(this IUnitOfWork work, IReadOnlyCollection<RevisionTarget> targets,
        string? remark = null, CancellationToken cancellationToken = default) where T : class, IApproveEntity, IRevisioned
        => ApplyAsync<T>(work, DirectApprovalAction.Submit, targets, remark, cancellationToken);

    public static Task<bool> ApproveAsync<T>(this IUnitOfWork work, IReadOnlyCollection<RevisionTarget> targets,
        string? remark = null, CancellationToken cancellationToken = default) where T : class, IApproveEntity, IRevisioned
        => ApplyAsync<T>(work, DirectApprovalAction.Approve, targets, remark, cancellationToken);

    public static Task<bool> UnSubmitAsync<T>(this IUnitOfWork work, IReadOnlyCollection<RevisionTarget> targets,
        string? remark = null, CancellationToken cancellationToken = default) where T : class, IApproveEntity, IRevisioned
        => ApplyAsync<T>(work, DirectApprovalAction.UnSubmit, targets, remark, cancellationToken);

    public static Task<bool> UnApproveAsync<T>(this IUnitOfWork work, IReadOnlyCollection<RevisionTarget> targets,
        string? remark = null, CancellationToken cancellationToken = default) where T : class, IApproveEntity, IRevisioned
        => ApplyAsync<T>(work, DirectApprovalAction.UnApprove, targets, remark, cancellationToken);

    internal static async Task<bool> ApplyAsync<T>(IUnitOfWork work, DirectApprovalAction action,
        IReadOnlyCollection<RevisionTarget> targets, string? remark, CancellationToken cancellationToken)
        where T : class, IApproveEntity, IRevisioned
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entities = work.LoadReviewed<T>(targets);
        foreach (var rule in work.ServiceProvider.GetServices<IDirectApprovalRule<T>>())
            rule.Validate(work, action, entities);
        foreach (var entity in entities) entity.ValidateTransition(action);

        // Keep cancellation and selection failures ahead of the first domain event.
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var entity in entities)
        {
            if (entity.DbContext == null) work.Attach(entity);
            await (action switch
            {
                DirectApprovalAction.Submit => entity.Submit<T>(remark),
                DirectApprovalAction.Approve => entity.Approve<T>(remark),
                DirectApprovalAction.UnSubmit => entity.UnSubmit<T>(remark),
                DirectApprovalAction.UnApprove => entity.UnApprove<T>(remark),
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            });
        }
        return true;
    }
}
