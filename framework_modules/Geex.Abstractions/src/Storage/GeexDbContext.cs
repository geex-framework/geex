using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

using Geex.Abstractions;
using Geex.Migrations;
using Geex.MongoDB.Entities.Utilities;
using Geex.Notifications;

using KellermanSoftware.CompareNetObjects;

using MediatX;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Core.Comparers;

using Nito.AsyncEx.Synchronous;

namespace Geex.Storage
{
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

            if (entity is IEntity geexEntity)
            {
                if (entity.Id.IsNullOrEmpty())
                {
                    this.DomainEvents.Enqueue(new EntityCreatedEvent<T>((T)geexEntity));
                    entity = base.Attach(entity);
                    // todo: 区分innerAttach和外部attach, innerAttach不进行校验逻辑
#pragma warning disable CS0618
                    geexEntity.Validate().WaitAndUnwrapException();
#pragma warning restore CS0618
                }
                else
                {
                    entity = base.Attach(entity);
                }

            }
            else
            {
                entity = base.Attach(entity);
            }

            return entity;
        }

        private readonly List<(IEntityBase Entity, Func<CancellationToken, Task> Delete)> _deferredDeletes = new();

        public async Task RemoveOnSave<T>(T entity, CancellationToken token = default) where T : class, IEntityBase
        {
            if (TryDiscardNew(entity)) return;
            if (SupportTransaction)
            {
                if (!Session.IsInTransaction) Session.StartTransaction();
                await DeleteAsync(entity, token);
            }
            else
            {
                DeferDelete(entity);
            }
        }

        private void DeferDelete<T>(T entity) where T : IEntityBase
        {
            Detach(entity);
            _deferredDeletes.Add((entity, cancellation => DeleteAsync<T>(entity.Id, cancellation)));
        }

        private bool _deferEntityDeletes;

        internal async Task DeleteEntitiesOnSave<T>(T[] entities) where T : IEntityBase
        {
            if (entities.Length == 0) return;
            // 同一次 GraphQL 请求的实体删除和关联写入应由外层工作单元一起提交.
            if (SupportTransaction && !Session.IsInTransaction) Session.StartTransaction();
            var previous = _deferEntityDeletes;
            _deferEntityDeletes = !SupportTransaction;
            try
            {
                // 同批中的先前实体可能已经级联删除了当前实体.
                foreach (var entity in entities)
                    if (ReferenceEquals(entity.DbContext, this)) await entity.DeleteAsync();
            }
            finally
            {
                _deferEntityDeletes = previous;
            }
        }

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
            if (!RequireDomainEventSuccess) return await SaveChangesCore(cancellation);
            try
            {
                if (!SupportTransaction)
                    throw new InvalidOperationException("要求领域事件成功的保存需要数据库事务支持.");
                if (!Session.IsInTransaction) Session.StartTransaction();
                return await SaveChangesCore(cancellation);
            }
            catch
            {
                // 失败事件已经出队, 重试需要使用新的工作单元.
                _requiredDomainEventSaveFailed = true;
                if (Session.IsInTransaction)
                {
                    try { await Session.AbortTransactionAsync(CancellationToken.None); }
                    catch (Exception rollbackError)
                    {
                        ServiceProvider.GetService<ILogger<GeexDbContext>>()?.LogError(rollbackError,
                            "Failed to abort required domain event transaction.");
                    }
                }
                throw;
            }
        }

        private async Task<MergedBulkWriteResult> SaveChangesCore(CancellationToken cancellation)
        {
            var logger = ServiceProvider.GetService<ILogger<GeexDbContext>>();

            var entities = MemoryDataCache.TypedCacheDictionary.Values.SelectMany(y => y.Values).OfType<IEntity>();
            foreach (var entity in entities)
            {
                entity.ValidateOnAttach().WaitAndUnwrapException(cancellation);
            }

            foreach (var pending in _deferredDeletes) await pending.Delete(cancellation);
            _deferredDeletes.Clear();

            if (this.DomainEvents.Any())
            {
                while (this.DomainEvents.TryDequeue(out var @event))
                {
                    try
                    {
                        if (RequireDomainEventSuccess)
                        {
                            if (Mediator == null) throw new InvalidOperationException("领域事件发布服务不可用.");
                            await Mediator.PublishRequired(@event, cancellation);
                        }
                        else await this.Mediator?.Publish(@event, cancellation);
                    }
                    catch (Exception ex)
                    {
                        logger?.LogError(ex, "Domain event failed to process: {event}", @event.ToJson());
                        if (RequireDomainEventSuccess) throw;
                    }
                }
            }

            var result = await base.SaveChanges(cancellation);

            return result;
        }

        public TResult RawCommand<TResult>(Command<TResult> command, ReadPreference readPreference = default,
            CancellationToken cancellationToken = default)
        {
            return DB.DefaultDb.RunCommand(this.Session, command, readPreference, cancellationToken);
        }

        /// <inheritdoc />
        public override async Task<long> DeleteAsync<T>(string id, CancellationToken cancellation = default)
        {
            var result = await base.DeleteAsync<T>(id, cancellation);
            if (result > 0)
            {
                this.DomainEvents.Enqueue(new EntityDeletedEvent<T>(id));
                return result;
            }
            return result;
        }

        /// <inheritdoc />
        public override  async Task<long> DeleteAsync<T>(T entity, CancellationToken cancellation = default)
        {
            if (_deferEntityDeletes)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!TryDiscardNew(entity)) DeferDelete(entity);
                return 1;
            }
            var result = await base.DeleteAsync<T>(entity, cancellation);
            if (result > 0)
            {
                this.DomainEvents.Enqueue(new EntityDeletedEvent<T>(entity.Id));
                return result;
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<long> DeleteAsync<T>(Expression<Func<T, bool>> expression, CancellationToken cancellation = default) where T : IEntityBase
        {
            ThrowIfCancellationNotSupported(cancellation);

            long deletedCount = 0;

            var cursor = await new Find<T, string>(this)
                               .Match(expression)
                               .Project(e => e.Id)
                               .Option(o => o.BatchSize = 100000)
                               .ExecuteCursorAsync(cancellation)
                               .ConfigureAwait(false);

            using (cursor)
            {
                while (await cursor.MoveNextAsync(cancellation).ConfigureAwait(false))
                {
                    if (cursor.Current.Any())
                    {
                        var toDeletes = cursor.Current;
                        var batchResult = await this.DeleteAsync<T>(toDeletes, cancellation);
                        deletedCount += batchResult;
                    }
                }
            }

            return deletedCount;
        }

        /// <inheritdoc />
        public override  async Task<long> DeleteTypedAsync<T>(CancellationToken cancellation = default)
        {
            var result = await base.DeleteTypedAsync<T>(cancellation);
            return result;
        }

        /// <inheritdoc />
        public override  async Task<long> DeleteAsync<T>(IEnumerable<string> ids, CancellationToken cancellation = default)
        {
            foreach (var id in ids)
            {
                this.DomainEvents.Enqueue(new EntityDeletedEvent<T>(id));
            }
            var result = await base.DeleteAsync<T>(ids, cancellation);
            return result;
        }

        /// <inheritdoc />
        public IQueryable<T> Query<T>() where T : IEntityBase
        {
            var query = base.Query<T>();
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
