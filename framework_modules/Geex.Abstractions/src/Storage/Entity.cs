using System;
using System.Threading;
using System.Threading.Tasks;

using Geex.Notifications;
using Geex.Validation;

using MediatX;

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

        /// <inheritdoc />
        public virtual Task<ValidationResult> Validate(CancellationToken cancellation = default)
            => Task.FromResult(ValidationResult.Success);
    }
}
