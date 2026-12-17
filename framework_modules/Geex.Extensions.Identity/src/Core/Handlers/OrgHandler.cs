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
        IRequestHandler<ImportOrgRequest, IEnumerable<IOrg>>,
        IRequestHandler<FixUserOrgRequest, bool>,
        IEventHandler<OrgCodeChangedEvent>,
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

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IOrg> Handle(CreateOrgRequest request, CancellationToken cancellationToken)
        {
            var tenant = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            var entity = Org.Create(Uow, tenant, request.Code, request.Name, request.OrgType);
            var userId = request.CreateUserId;
            // 区域创建者自动拥有Org权限
            if (!userId.IsNullOrEmpty())
            {
                var user = Uow.VisibleUsers(Uow.ServiceProvider.GetRequiredService<ICurrentUser>())
                    .InTenant(entity.TenantCode).SingleOrDefault(x => x.Id == userId)
                    ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户不存在或不可访问.");
                await user.AddOrg(entity);
            }

            // 拥有上级Org权限的用户自动获得新增子Org的权限
            var upperUsers = Uow.Query<User>().InTenant(entity.TenantCode).Where(x => x.OrgCodes.Contains(entity.ParentOrgCode)).ToList();
            foreach (var upperUser in upperUsers)
            {
                await upperUser.AddOrg(entity);
            }

            return entity;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<bool> Handle(FixUserOrgRequest request, CancellationToken cancellationToken)
        {
            var current = Uow.ServiceProvider.GetRequiredService<ICurrentUser>();
            if (!current.IsSuperAdmin || !string.IsNullOrEmpty(Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code))
                throw new BusinessException(GeexExceptionType.Forbidden, message: "仅宿主超级管理员可修复跨租户组织关系.");

            using var _ = Uow.DbContext.DisableAllDataFilters();
            var unassigned = Uow.Query<User>().Where(x => !x.OrgCodes.Any() && !string.IsNullOrEmpty(x.TenantCode)).ToList();
            foreach (var group in unassigned.GroupBy(x => x.TenantCode!))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tenant = group.Key;
                var orgs = Uow.Query<Org>().InTenant(tenant);
                var matches = orgs.Where(x => x.Code == tenant).Take(2).ToList();
                if (matches.Count == 0)
                    matches = orgs.Where(x => x.Name == "集团总部").Take(2).ToList();
                if (matches.Count > 1)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"租户 {tenant} 的总部不唯一.");
                var root = matches.SingleOrDefault() ?? Org.Create(Uow, tenant, tenant, "公司总部", OrgTypeEnum.Default);
                Uow.RequireOrganizations(tenant, [root.Code]);
                foreach (var user in group)
                    await user.AddOrg(root);
            }
            return true;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IOrg> Handle(UpdateOrgRequest request, CancellationToken cancellationToken)
        {
            var org = await Uow.Query<Org>().OneAsync(request.Id, cancellationToken: cancellationToken);
            if (org == null) throw new BusinessException(GeexExceptionType.NotFound);
            var code = org.Code;
            org.UpdateOrg(request);
            if (org.Code == code) await NotifyAfterCommit();
            return org;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<bool> Handle(MoveOrgRequest request, CancellationToken cancellationToken)
        {
            var org = await Uow.Query<Org>().OneAsync(request.Id, cancellationToken: cancellationToken);
            if (org == null) throw new BusinessException(GeexExceptionType.NotFound);
            org.MoveToParent(request.NewParentOrgCode);
            return true;
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IEnumerable<IOrg>> Handle(ImportOrgRequest request, CancellationToken cancellationToken)
        {
            var createdOrgs = new List<IOrg>();
            var tenant = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            var tenantOrgs = Uow.Query<Org>().InTenant(tenant);
            var imported = new HashSet<string>();

            foreach (var item in request.OrgItems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var code = item.Code;
                if (!string.IsNullOrEmpty(item.ParentOrgCode))
                {
                    Org.RequireUnambiguousParent(tenantOrgs, item.ParentOrgCode, required: true);
                    code = item.ParentOrgCode + "." + code[(code.LastIndexOf('.') + 1)..];
                }

                var matches = tenantOrgs.Where(x => x.Code == code).Take(2).ToList();
                if (!imported.Add(code) || matches.Count > 1)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"组织编码 {code} 重复, 请先核对组织.");
                if (matches.SingleOrDefault() is { } existing)
                {
                    existing.UpdateOrg(UpdateOrgRequest.New(existing.Id, item.Name, code, item.OrgType));
                    await NotifyAfterCommit();
                    createdOrgs.Add(existing);
                }
                else
                {
                    createdOrgs.Add(Org.Create(Uow, tenant, code, item.Name, item.OrgType));
                }
            }

            return createdOrgs;
        }

        public Task Handle(OrgCodeChangedEvent notification, CancellationToken cancellationToken) => NotifyAfterCommit();

        public Task Handle(EntityCreatedEvent<Org> notification, CancellationToken cancellationToken) => NotifyAfterCommit();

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
