using System;
using System.Threading;
using System.Threading.Tasks;

using Geex.Notifications;
using Geex.Validation;

using MediatX;
using Microsoft.Extensions.DependencyInjection;

using MongoDB.Entities;

namespace Geex.Storage
{
    public interface IEntity : IEntityBase
    {

        public void AddDomainEvent(params IEvent[] events);
        /// <summary>工作单元在保存前异步校验跟踪中的实体.</summary>
        public Task<ValidationResult> Validate(CancellationToken cancellation = default);
        internal IEvent CreatedEvent();
    }
    public abstract class Entity<T> : EntityBase<T>, IEntity, IHasId where T : class, IEntityBase
    {
        public Entity()
        {
            CreatedOn = DateTimeOffset.MinValue;
            ModifiedOn = DateTimeOffset.MinValue;
        }

        public void AddDomainEvent(params IEvent[] events)
        {
            foreach (var @event in events)
            {
                (this.DbContext as GeexDbContext)?.DomainEvents.Enqueue(@event);
            }
        }

        // Attach<IOrg> 和 Attach<Org> 必须通知同一组处理器. 事件类型由 Entity<T> 确定.
        IEvent IEntity.CreatedEvent() => new EntityCreatedEvent<T>(this as T
            ?? throw new InvalidOperationException($"Entity type must implement {typeof(T).Name}."));

        /// <inheritdoc />
        protected IUnitOfWork Uow => base.DbContext as IUnitOfWork;

        /// <summary>涉及作用域内其他服务的写入应使用同一个工作单元.</summary>
        protected IUnitOfWork RequireTracked()
            => RequireTracked(DbContext?.ServiceProvider.GetRequiredService<IUnitOfWork>());

        /// <summary>无跟踪副本也携带上下文. 登记关联写入前先确认当前实例会一起保存.</summary>
        protected IUnitOfWork RequireTracked(IUnitOfWork work)
        {
            var context = DbContext;
            if (context == null || work == null || !ReferenceEquals(work.DbContext, context) ||
                Id == null || !ReferenceEquals(context.MemoryDataCache.Get<T>(Id), this))
                throw new InvalidOperationException("请在当前工作单元中创建或跟踪要修改的实体.");
            return work;
        }

        /// <inheritdoc />
        public virtual Task<ValidationResult> Validate(CancellationToken cancellation = default)
            => Task.FromResult(ValidationResult.Success);
    }
}
