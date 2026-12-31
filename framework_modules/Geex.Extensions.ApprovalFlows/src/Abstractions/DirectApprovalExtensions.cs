using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.ApprovalFlows;

/// <summary>Validate all selected entities assignable to T once per registration, without mutating them or raising events.</summary>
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
        string? remark = null, CancellationToken cancellationToken = default, bool backToSubmitted = false)
        where T : class, IApproveEntity, IRevisioned
        => ApplyAsync<T>(work, DirectApprovalAction.UnApprove, targets, remark, cancellationToken, backToSubmitted);

    internal static async Task<bool> ApplyAsync<T>(IUnitOfWork work, DirectApprovalAction action,
        IReadOnlyCollection<RevisionTarget> targets, string? remark, CancellationToken cancellationToken, bool backToSubmitted = false)
        where T : class, IApproveEntity, IRevisioned
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entities = work.LoadReviewed<T>(targets);
        // The query contract can be an interface. Shared rules must see one batch across all implementations.
        var entityTypes = entities.Select(entity => entity.GetType()).Distinct();
        foreach (var contract in entityTypes.SelectMany(RuleContracts).Distinct())
            For(contract).Validate(work, action, entities);
        foreach (var entity in entities) entity.ValidateTransition(action);

        // Keep cancellation and selection failures ahead of the first domain event.
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var entity in entities)
        {
            if (entity.DbContext == null) work.Attach(entity);
            await For(entity.GetType()).Apply(entity, action, remark, backToSubmitted);
        }
        return true;
    }

    private static IEnumerable<Type> RuleContracts(Type type)
    {
        for (var current = type; current != null && IsContract(current); current = current.BaseType)
            yield return current;
        foreach (var contract in type.GetInterfaces().Where(IsContract))
            yield return contract;

        static bool IsContract(Type candidate) =>
            typeof(IApproveEntity).IsAssignableFrom(candidate) && typeof(IRevisioned).IsAssignableFrom(candidate);
    }

    // Cache only stateless dispatchers. Rules belong to the calling unit of work's scope.
    private static readonly ConcurrentDictionary<Type, IDispatcher> Dispatchers = new();

    private static IDispatcher For(Type type) => Dispatchers.GetOrAdd(type, static t =>
        (IDispatcher)Activator.CreateInstance(typeof(Dispatcher<>).MakeGenericType(t))!);

    private interface IDispatcher
    {
        void Validate(IUnitOfWork work, DirectApprovalAction action, IReadOnlyList<IApproveEntity> selection);
        Task Apply(IApproveEntity entity, DirectApprovalAction action, string? remark, bool backToSubmitted);
    }

    private sealed class Dispatcher<T> : IDispatcher where T : class, IApproveEntity, IRevisioned
    {
        public void Validate(IUnitOfWork work, DirectApprovalAction action, IReadOnlyList<IApproveEntity> selection)
        {
            var batch = selection as IReadOnlyList<T>;
            foreach (var rule in work.ServiceProvider.GetServices<IDirectApprovalRule<T>>())
                rule.Validate(work, action, batch ??= selection.OfType<T>().ToArray());
        }

        public Task Apply(IApproveEntity entity, DirectApprovalAction action, string? remark, bool backToSubmitted) =>
            action switch
            {
                DirectApprovalAction.Submit => entity.Submit<T>(remark),
                DirectApprovalAction.Approve => entity.Approve<T>(remark),
                DirectApprovalAction.UnSubmit => entity.UnSubmit<T>(remark),
                DirectApprovalAction.UnApprove => entity.UnApprove<T>(remark, backToSubmitted),
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };
    }
}
