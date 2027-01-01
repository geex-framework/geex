using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Geex.Storage;
using MediatX;
using MongoDB.Entities;

namespace Geex;

public interface IBus
{
    public IMediator Mediator { get; }

    /// <summary>Asynchronously send a request to a single handler</summary>
    /// <typeparam name="TResponse">Response type</typeparam>
    /// <param name="request">Request object</param>
    /// <param name="cancellationToken">Optional cancellation token</param>
    /// <returns>A task that represents the send operation. The task result contains the handler response</returns>
    Task<TResponse> Request<TResponse>(
        IRequest<TResponse> request,
        CancellationToken cancellationToken = default) =>
        Mediator.Send(request, cancellationToken);

    /// <summary>
    /// Asynchronously send a request to a single handler with no response
    /// </summary>
    /// <param name="request">Request object</param>
    /// <param name="cancellationToken">Optional cancellation token</param>
    /// <returns>A task that represents the send operation.</returns>
    Task Request<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => Mediator.Send(request, cancellationToken);

    /// <summary>
    /// Asynchronously send an object request to a single handler via dynamic dispatch
    /// </summary>
    /// <param name="request">Request object</param>
    /// <param name="cancellationToken">Optional cancellation token</param>
    /// <returns>A task that represents the send operation. The task result contains the type erased handler response</returns>
    Task<object?> Request(object request, CancellationToken cancellationToken = default) => Mediator.Send(request, cancellationToken);

    /// <summary>Asynchronously send a notification to multiple handlers</summary>
    /// <param name="event">Notification object</param>
    /// <param name="cancellationToken">Optional cancellation token</param>
    /// <returns>A task that represents the publish operation.</returns>
    Task Notify(object @event, CancellationToken cancellationToken = default) => Mediator.Publish(@event, cancellationToken);

    /// <summary>Asynchronously send a notification to multiple handlers</summary>
    /// <param name="event">Notification object</param>
    /// <param name="cancellationToken">Optional cancellation token</param>
    /// <returns>A task that represents the publish operation.</returns>
    Task Notify<TEvent>(TEvent @event, CancellationToken cancellationToken = default) where TEvent : IEvent => Mediator.Publish(@event, cancellationToken);
}

public interface IRepository
{
    IQueryable<T> Query<T>() where T : IEntityBase;
    IServiceProvider ServiceProvider { get; }
}
public interface IUnitOfWork : IRepository, IBus, IDisposable
{
    GeexDbContext DbContext => this as GeexDbContext;
    public event Func<Task>? PreSaveChanges;
    public event Func<Task>? PostSaveChanges;
    T Attach<T>(T entity) where T : IEntityBase;
    T AttachNoTracking<T>(T entity) where T : IEntityBase;
    IEnumerable<T> Attach<T>(IEnumerable<T> entities) where T : IEntityBase;

    /// <inheritdoc />
    Task<MergedBulkWriteResult> SaveChanges(CancellationToken cancellation = default);

    public Task<long> DeleteAsync<T>(string id, CancellationToken cancellation = default)
            where T : IEntityBase;

    /// <summary>pims 旧契约：删除单个实体（走 GeexDbContext 跟踪删除链）。</summary>
    public Task<long> DeleteAsync<T>(T entity, CancellationToken cancellation = default)
        where T : IEntityBase;

    /// <summary>按当前数据范围匹配实体并执行各自的删除规则.</summary>
    public Task<long> DeleteAsync<T>(Expression<Func<T, bool>> expression,
        CancellationToken cancellation = default) where T : IEntityBase;

    /// <summary>若选择为空或任一目标不可见, 则工作单元应在执行删除前拒绝整批请求.</summary>
    public Task<long> DeleteAsync<T>(IEnumerable<string> ids,
        CancellationToken cancellation = default) where T : IEntityBase;

    public IAsyncDisposable StartExplicitTransaction();
    public bool IsInExplicitTransaction { get; }
    public Task CommitExplicitTransaction();
}
