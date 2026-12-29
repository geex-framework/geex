using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

using Geex.Migrations;
using Geex.MongoDB.Entities.Utilities;
using Geex.Notifications;
using Geex.Validation;

using KellermanSoftware.CompareNetObjects;

using MediatX;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Core.Comparers;

namespace Geex.Storage
{
    /// <summary>跨作用域管理的记录可以指定另一个需要刷新数据的租户. 此契约不参与查询过滤.</summary>
    public interface IRevisionChangeTarget
    {
        string? TargetTenantCode { get; }
    }

    public interface IRevisionChangePublisher
    {
        void Enlist(DbContext work, IRevisioned entity);
    }

    public class GeexDbContext : DbContext, IUnitOfWork
    {
        static GeexDbContext()
        {
            BsonDataDiffer._compareLogic.Config.CustomComparers.Add(new EnumerationComparer(RootComparerFactory.GetRootComparer()));
        }

        /// <inheritdoc />
        public IMediator Mediator { get; }
        public GeexDbContext(IServiceProvider serviceProvider = default, string database = default,
            ClientSessionOptions options = null, bool entityTrackingEnabled = true) : base(serviceProvider, database, options, entityTrackingEnabled)
        {
            Mediator = serviceProvider.GetService<IMediator>();
        }

        public override T Attach<T>(T entity)
        {
            if (Equals(entity, default(T)))
            {
                return default;
            }

            var created = entity.Id.IsNullOrEmpty();
            entity = base.Attach(entity);
            if (created && entity is IEntity geexEntity)
                DomainEvents.Enqueue(geexEntity.CreatedEvent());
            return entity;
        }

        private readonly List<(IEntityBase Entity, Func<CancellationToken, Task> Delete)> _deferredDeletes = new();

        public override async Task<long> DeleteAsync<T>(IEnumerable<T> entities, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            var targets = entities.ToArray();
            if (targets.Any(entity => !ReferenceEquals(entity.DbContext, this)))
                throw new InvalidOperationException("待删除的实体必须属于当前工作单元.");
            if (!SupportTransaction && targets.Where(entity => !IsPendingCreation(entity))
                    .Select(entity => entity.Id).Distinct().Skip(1).Any())
                throw new InvalidOperationException("批量删除多条已保存记录需要数据库事务支持.");
            var count = 0L;
            foreach (var entity in targets)
            {
                // 先前对象可能已级联删除当前对象.
                if (ReferenceEquals(entity.DbContext, this)) count += await entity.DeleteAsync(cancellation);
            }
            return count;
        }

        private bool IsPendingCreation(IEntityBase entity) =>
            entity is IEntity draft && !DbDataCache[entity.GetType()].ContainsKey(entity.Id)
                && DomainEvents.Contains(draft.CreatedEvent());

        private bool TryDiscardNew<T>(T entity) where T : IEntityBase
        {
            var created = DomainEvents.OfType<EntityCreatedEvent<T>>().FirstOrDefault(item => ReferenceEquals(item.entity, entity));
            if (created == null) return false;
            for (int i = DomainEvents.Count; i > 0; i--)
            {
                var pending = DomainEvents.Dequeue();
                if (!ReferenceEquals(pending, created)) DomainEvents.Enqueue(pending);
            }
            Detach(entity);
            return true;
        }

        public override IEnumerable<T> Attach<T>(IEnumerable<T> entities)
        {
            return entities.Select(this.Attach).ToList();
        }
        public Queue<IEvent> DomainEvents { get; } = new Queue<IEvent>();
        // 需要事件回写与实体保存共同成功的工作单元可启用失败传播.
        public bool RequireDomainEventSuccess { get; set; }
        private bool _requiredDomainEventSaveFailed;

        /// <inheritdoc />
        public override Task<MergedBulkWriteResult> SaveChanges(CancellationToken cancellation = default)
        {
            return OperationDiagnostics.Current is { } trace
                ? MeasureSave(trace, cancellation)
                : SaveWithDomainEvents(cancellation);
        }

        private async Task<MergedBulkWriteResult> MeasureSave(OperationDiagnostics trace, CancellationToken cancellation)
        {
            var start = Stopwatch.GetTimestamp();
            var success = false;
            try
            {
                var result = await SaveWithDomainEvents(cancellation);
                success = true;
                return result;
            }
            finally
            {
                trace.Saved(start, success);
            }
        }

        private async Task<MergedBulkWriteResult> SaveWithDomainEvents(CancellationToken cancellation)
        {
            ThrowIfTransactionAborted();
            if (_requiredDomainEventSaveFailed)
                throw new InvalidOperationException("要求领域事件成功的工作单元已失败, 请在新工作单元中重试.");
            try
            {
                if (RequireDomainEventSuccess) EnsureDomainEventTransaction();
                await ProcessPendingChangesAsync(cancellation);
                return await base.SaveChanges(cancellation);
            }
            catch when (RequireDomainEventSuccess)
            {
                // 失败事件已经出队, 重试需要使用新的工作单元.
                _requiredDomainEventSaveFailed = true;
                if (Session.IsInTransaction)
                {
                    try { await AbortTransactionAsync(CancellationToken.None); }
                    catch (Exception rollbackError)
                    {
                        ServiceProvider.GetService<ILogger<GeexDbContext>>()?.LogError(rollbackError,
                            "Failed to abort required domain event transaction.");
                    }
                }
                throw;
            }
        }

        private void EnsureDomainEventTransaction()
        {
            if (!SupportTransaction)
                throw new InvalidOperationException("要求领域事件成功的保存需要数据库事务支持.");
            if (!Session.IsInTransaction) Session.StartTransaction();
        }

        internal override async Task ProcessPendingChangesAsync(CancellationToken cancellation)
        {
            while (DomainEvents.Count != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var @event = DomainEvents.Dequeue();
                try
                {
                    if (RequireDomainEventSuccess)
                    {
                        // A save hook or an earlier event can introduce the first required event.
                        if (!Session.IsInTransaction) EnsureDomainEventTransaction();
                        if (Mediator == null) throw new InvalidOperationException("领域事件发布服务不可用.");
                        await Mediator.PublishRequired(@event, cancellation);
                    }
                    else if (Mediator != null) await Mediator.Publish(@event, cancellation);
                }
                catch (Exception ex)
                {
                    ServiceProvider.GetService<ILogger<GeexDbContext>>()?.LogError(ex,
                        "Failed to process domain event {EventType}.", @event.GetType().FullName);
                    if (RequireDomainEventSuccess) throw;
                }
            }
        }

        internal override async Task ValidateTrackedEntitiesAsync(IEnumerable<IEntityBase> entities, CancellationToken cancellation)
        {
            foreach (var entity in entities.OfType<IEntity>())
            {
                cancellation.ThrowIfCancellationRequested();
                var result = await entity.Validate(cancellation);
                if (result != ValidationResult.Success)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, null,
                        $"{result.ErrorMessage}{Environment.NewLine}{string.Join(",", result.MemberNames)}");
            }
        }

        internal override void RevisionWritten(IRevisioned entity)
            => ServiceProvider.GetService<IRevisionChangePublisher>()?.Enlist(this, entity);

        internal override async Task PersistDeferredDeletesAsync(CancellationToken cancellation)
        {
            foreach (var pending in _deferredDeletes) await pending.Delete(cancellation);
            _deferredDeletes.Clear();
        }

        public TResult RawCommand<TResult>(Command<TResult> command, ReadPreference readPreference = default,
            CancellationToken cancellationToken = default)
        {
            return DB.DefaultDb.RunCommand(this.Session, command, readPreference, cancellationToken);
        }

        /// <inheritdoc />
        public override Task<long> DeleteAsync<T>(string id, CancellationToken cancellation = default)
            => DeleteAsync<T>([id], cancellation);

        protected internal override async Task<long> DeleteTrackedAsync<T>(T entity, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (TryDiscardNew(entity)) return 0;
            if (!SupportTransaction && entity is IRevisioned)
                throw new InvalidOperationException("Deleting revisioned entities requires a MongoDB transaction.");

            if (!SupportTransaction)
            {
                Detach(entity);
                _deferredDeletes.Add((entity, token => DeleteDeferred(entity, token)));
                DomainEvents.Enqueue(new EntityDeletedEvent<T>(entity.Id));
                return 1;
            }

            if (!Session.IsInTransaction) Session.StartTransaction();
            var result = await base.DeleteTrackedAsync(entity, cancellation);
            if (result > 0)
            {
                if (entity is IRevisioned revisioned) RevisionWritten(revisioned);
                DomainEvents.Enqueue(new EntityDeletedEvent<T>(entity.Id));
            }
            return result;
        }

        private static BusinessException MissingDeleteTarget() =>
            new(GeexExceptionType.ValidationFailed, message: "部分记录不存在或不可访问, 请刷新后重试.");

        private async Task DeleteDeferred<T>(T entity, CancellationToken cancellation) where T : IEntityBase
        {
            if (await base.DeleteAsync<T>(entity.Id, cancellation) == 0)
                throw MissingDeleteTarget();
        }

        /// <inheritdoc />
        public Task<long> DeleteAsync<T>(Expression<Func<T, bool>> expression, CancellationToken cancellation = default)
            where T : IEntityBase
        {
            cancellation.ThrowIfCancellationRequested();
            if (SupportTransaction && !Session.IsInTransaction) Session.StartTransaction();
            return DeleteAsync<T>(Query<T>().Where(expression), cancellation);
        }

        /// <inheritdoc />
        public override Task<long> DeleteAsync<T>(IEnumerable<string> ids, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            var targets = ids.Distinct().ToArray();
            if (targets.Length == 0 || targets.Any(string.IsNullOrWhiteSpace))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择要删除的记录.");

            if (SupportTransaction && !Session.IsInTransaction) Session.StartTransaction();
            // Tracked queries merge local instances without reading those IDs from the transaction snapshot.
            var tracked = MemoryDataCache[typeof(T)];
            var cachedIds = new List<string>();
            foreach (var id in targets)
            {
                if (!tracked.TryGetValue(id, out var cached)) continue;
                if (!IsPendingCreation(cached)) cachedIds.Add(id);
            }
            if (cachedIds.Count > 0 && Query<T>().AsNoTracking().Count(x => cachedIds.Contains(x.Id)) != cachedIds.Count)
                throw MissingDeleteTarget();
            var entities = Query<T>().Where(x => targets.Contains(x.Id)).ToArray();
            if (entities.Length != targets.Length)
                throw MissingDeleteTarget();
            return DeleteAsync<T>(entities, cancellation);
        }

        /// <inheritdoc />
        public IQueryable<T> Query<T>() where T : IEntityBase => base.Query<T>();

        internal override IQueryable<T> ExcludeDeferredDeletes<T>(IQueryable<T> query)
        {
            if (_deferredDeletes.Count == 0) return query;
            var removedIds = _deferredDeletes.Where(item => item.Entity is T).Select(item => item.Entity.Id).ToArray();
            return removedIds.Length == 0 ? query : query.Where(entity => !removedIds.Contains(entity.Id));
        }

        protected internal virtual async Task MigrateAsync(DbMigration migration)
        {
            var sw = new Stopwatch();
            // 默认的Session超时太短, 给Migration更多的超时时间
            var migrationName = migration.GetType().Name;

            sw.Start();
            await migration.UpgradeAsync(this);
            sw.Stop();
            await SaveChanges();
            var mig = new Migration
            {
                Number = migration.Number,
                Name = migrationName,
                TimeTakenSeconds = sw.Elapsed.TotalSeconds
            };
            this.Attach(mig);
            await SaveChanges();
        }

        public T Create<T>()
        {
            return ActivatorUtilities.CreateInstance<T>(ServiceProvider);
        }
    }
    public static class ActivatorUtilitiesExtensions
    {
        public static T CreateInstance<T>(this IServiceProvider serviceProvider, params object[] parameters)
        {
            return ActivatorUtilities.CreateInstance<T>(serviceProvider, parameters);
        }
    }
}
