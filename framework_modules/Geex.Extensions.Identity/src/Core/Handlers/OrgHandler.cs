using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.ClientNotification;
using Geex.MultiTenant;
using Geex.Notifications;
using Geex.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using MediatX;

using MongoDB.Entities;


namespace Geex.Extensions.Identity.Core.Handlers
{
    public class OrgHandler :
        IRequestHandler<QueryRequest<IOrg>, IQueryable<IOrg>>,
        IRequestHandler<CreateOrgRequest, IOrg>,
        IRequestHandler<UpdateOrgRequest, IOrg>,
        IRequestHandler<MoveOrgRequest, bool>,
        IRequestHandler<DeleteOrgRequest, bool>,
        IRequestHandler<ImportOrgRequest, IEnumerable<IOrg>>,
        IRequestHandler<FixUserOrgRequest, bool>,
        IEventHandler<OrgCodeChangedEvent>,
        IEventHandler<OrgCodesAssignedEvent>,
        IEventHandler<OrgDetailsChangedEvent>,
        IEventHandler<EntityCreatedEvent<Org>>,
        IEventHandler<EntityDeletedEvent<Org>>
    {
        public IUnitOfWork Uow { get; }

        public OrgHandler(IUnitOfWork uow)
        {
            Uow = uow;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IQueryable<IOrg>> Handle(QueryRequest<IOrg> request, CancellationToken cancellationToken)
        {
            return Uow.Query<IOrg>().WhereIf(request.Filter != default, request.Filter);
        }

        internal static List<Org> PrepareDeletion(IUnitOfWork work, string[] ids)
        {
            var targets = ids.Distinct().ToArray();
            if (targets.Length == 0 || targets.Any(string.IsNullOrWhiteSpace))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择要删除的组织.");
            var selected = work.Query<Org>().Where(x => targets.Contains(x.Id)).ToList();
            if (selected.Count != targets.Length)
                throw new BusinessException(GeexExceptionType.Conflict, message: "部分组织不存在或不可访问, 请刷新后重试.");
            return Org.LoadTrees(work, selected);
        }

        public async Task<bool> Handle(DeleteOrgRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Uow.DbContext.SupportTransaction && !Uow.DbContext.Session.IsInTransaction)
                Uow.DbContext.Session.StartTransaction();
            var scope = Org.LoadTrees(Uow, Uow.LoadReviewed<Org>(request.Targets).ToList());
            if (!scope.Select(org => org.Id).ToHashSet().SetEquals(request.ExpectedIds))
                throw new WriteConflictException(WriteConflictReason.SelectionChanged, "组织删除范围已变化, 请刷新后重新确认.");
            await Org.DeleteTreesAsync(scope, cancellationToken);
            return true;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual Task<IOrg> Handle(CreateOrgRequest request, CancellationToken cancellationToken)
        {
            var tenant = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            User? creator = null;
            if (!string.IsNullOrEmpty(request.CreateUserId))
            {
                creator = Uow.VisibleUsers(Uow.ServiceProvider.GetRequiredService<ICurrentUser>())
                    .InTenant(tenant).SingleOrDefault(x => x.Id == request.CreateUserId)
                    ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户不存在或不可访问.");
            }

            var entity = Org.Create(Uow, tenant, request.Code, request.Name, request.OrgType);
            creator?.AddOrg(entity);
            return Task.FromResult<IOrg>(entity);
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual Task<bool> Handle(FixUserOrgRequest request, CancellationToken cancellationToken)
        {
            if (!Uow.ServiceProvider.GetRequiredService<ICurrentUser>().IsSuperAdmin)
                throw new BusinessException(GeexExceptionType.Forbidden, message: "仅超级管理员可修复当前租户的组织关系.");

            cancellationToken.ThrowIfCancellationRequested();
            var tenant = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            var users = Uow.Query<User>().InTenant(tenant).Where(x => !x.OrgCodes.Any()).ToList();
            if (users.Count == 0) return Task.FromResult(true);

            var orgs = Uow.Query<Org>().InTenant(tenant);
            var matches = orgs.Where(x => x.Code == Org.DefaultRootCode).Take(2).ToList();
            if (matches.Count == 0)
                matches = orgs.Where(x => !x.Code.Contains(".")).Take(2).ToList();
            var root = matches switch
            {
                [var existing] => existing,
                [] when !orgs.Any() => Org.Create(Uow, tenant, Org.DefaultRootCode, "公司总部", OrgTypeEnum.Default),
                _ => throw new BusinessException(GeexExceptionType.ValidationFailed, message: "当前租户无法确定唯一根组织, 请先核对组织结构.")
            };
            root.MarkRevisionChanged();
            foreach (var user in users)
            {
                cancellationToken.ThrowIfCancellationRequested();
                user.AddOrg(root);
            }
            return Task.FromResult(true);
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual Task<IOrg> Handle(UpdateOrgRequest request, CancellationToken cancellationToken)
            => Uow.UpdateOrgAsync(request, cancellationToken);

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<bool> Handle(MoveOrgRequest request, CancellationToken cancellationToken)
        {
            var org = await Uow.Query<Org>().OneAsync(request.Id, cancellationToken: cancellationToken);
            if (org == null) throw new BusinessException(GeexExceptionType.NotFound);
            org.MoveToParent(request);
            return true;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual Task<IEnumerable<IOrg>> Handle(ImportOrgRequest request, CancellationToken cancellationToken)
        {
            var tenant = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            var tenantOrgs = Uow.Query<Org>().InTenant(tenant);
            var imported = new HashSet<string>();
            var rows = request.OrgItems.Select((item, index) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var code = item.Code;
                if (!string.IsNullOrEmpty(item.ParentOrgCode))
                    code = item.ParentOrgCode + "." + code[(code.LastIndexOf('.') + 1)..];
                if (!imported.Add(code))
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"组织编码 {code} 重复, 请先核对组织.");
                return (item, index, code);
            }).ToList();

            // 继承成员时父组织必须已挂接, 返回结果仍与输入行一一对应.
            var result = new IOrg[rows.Count];
            foreach (var (item, index, code) in rows.OrderBy(row => row.code.Count(c => c == '.')))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.IsNullOrEmpty(item.ParentOrgCode))
                    Org.RequireUnambiguousParent(tenantOrgs, item.ParentOrgCode, required: true);
                var matches = tenantOrgs.Where(x => x.Code == code).Take(2).ToList();
                if (matches.Count > 1)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"组织编码 {code} 重复, 请先核对组织.");
                if (matches.SingleOrDefault() is { } existing)
                {
                    existing.UpdateOrg(UpdateOrgRequest.New(existing.Id, existing.Revision, item.Name, code, item.OrgType));
                    result[index] = existing;
                }
                else
                {
                    result[index] = Org.Create(Uow, tenant, code, item.Name, item.OrgType);
                }
            }

            return Task.FromResult<IEnumerable<IOrg>>(result);
        }

        Task MediatR.INotificationHandler<OrgDetailsChangedEvent>.Handle(OrgDetailsChangedEvent notification, CancellationToken cancellationToken) => NotifyAfterCommit();

        public Task Handle(OrgCodeChangedEvent notification, CancellationToken cancellationToken) => NotifyAfterCommit();

        Task MediatR.INotificationHandler<OrgCodesAssignedEvent>.Handle(OrgCodesAssignedEvent notification, CancellationToken cancellationToken)
            => Org.ReleaseReusedCodes(Uow.DbContext, cancellationToken);

        public Task Handle(EntityCreatedEvent<Org> notification, CancellationToken cancellationToken)
        {
            Org.ScheduleCodeCheck(Uow);
            return NotifyAfterCommit();
        }

        public Task Handle(EntityDeletedEvent<Org> notification, CancellationToken cancellationToken) => NotifyAfterCommit();

        private Task NotifyAfterCommit()
        {
            Uow.DbContext.AfterSave(typeof(OrgHandler), PublishChange);
            return Task.CompletedTask;
        }

        private async Task PublishChange()
        {
            try
            {
                using var timeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(5));
                await Uow.ClientNotify(new DataChangeClientNotify(DataChangeType.Org), timeout.Token);
            }
            catch (System.Exception error)
            {
                Uow.ServiceProvider.GetService<ILogger<OrgHandler>>()?.LogWarning(error, "Organization saved but realtime delivery failed.");
            }
        }
    }
}
