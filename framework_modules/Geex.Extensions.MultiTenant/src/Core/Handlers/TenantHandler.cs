using Geex.Extensions.Identity.Core.Entities;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.MultiTenant.Api;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.MultiTenant.Core.Providers;
using MediatX;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;

namespace Geex.Extensions.MultiTenant.Core.Handlers
{
    public class TenantHandler : ICommonHandler<ITenant, Tenant>,
        IRequestHandler<CreateTenantRequest, ITenant>,
        IRequestHandler<ProvisionTenantRequest, ITenant>,
        IRequestHandler<EditTenantRequest, ITenant>,
        IRequestHandler<SetTenantAvailabilityRequest, bool>,
        IRequestHandler<ToggleTenantAvailabilityRequest, bool>,
        IRequestHandler<SyncExternalTenantRequest, ITenant>
    {

        /// <inheritdoc />
        public IUnitOfWork Uow { get; }
        private readonly IExternalTenantSyncProvider _externalTenantSyncProvider;

        /// <summary>pims 旧契约：创建租户（转调 V11 Uow.Create 创建链）。</summary>
        public Task<ITenant> Handle(CreateTenantRequest request, CancellationToken cancellationToken)
            => Task.FromResult<ITenant>(Uow.Create(request));

        public TenantHandler(IUnitOfWork uow, IExternalTenantSyncProvider externalTenantSyncProvider)
        {
            this.Uow = uow;
            _externalTenantSyncProvider = externalTenantSyncProvider;
        }

        private Tenant GetRequiredTenant(string code) =>
            Uow.Query<Tenant>().FirstOrDefault(x => x.Code == code)
            ?? throw new BusinessException(GeexExceptionType.NotFound, message: $"租户不存在[{code}]");

        /// <inheritdoc />
        public async Task<ITenant> Handle(ProvisionTenantRequest request, CancellationToken cancellationToken)
        {
            var initialization = request.Initialization;

            if (string.IsNullOrWhiteSpace(initialization.AdminUsername) ||
                string.IsNullOrWhiteSpace(initialization.Password) ||
                request.Tenant.AllowedPermissions is { HasValue: true, Value: not { Count: > 0 } })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请填写管理员账号和初始密码并选择权限.");

            await Uow.RequirePermission(MultiTenantPermission.TenantPermission.Create);
            var tenant = Uow.Create(request.Tenant);

            using var scope = Uow.GetCurrentTenant()!.Change(tenant.Code);
            var org = await Uow.Request(new CreateOrgRequest { Code = Org.DefaultRootCode, Name = tenant.Name }, cancellationToken);
            // The administrator role is assigned only to the named account, never to subsequent registrations.
            cancellationToken.ThrowIfCancellationRequested();
            var role = Uow.Query<Role>().InTenant(tenant.Code).Single(r => r.Code == Role.AdminCode);
            Uow.Create(new CreateUserRequest
            {
                Username = initialization.AdminUsername.Trim(),
                Nickname = initialization.AdminUsername.Trim(),
                Password = initialization.Password,
                RoleIds = [role.Id],
                Organizations = [new(org.Id, org.Code)]
            });
            return tenant;
        }

        /// <inheritdoc />
        public async Task<ITenant> Handle(EditTenantRequest request, CancellationToken cancellationToken)
        {
            if (!request.Name.HasValue && !request.PermissionLimit.HasValue)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请提供要修改的租户名称或权限配置.");
            if (request.Name.HasValue && string.IsNullOrWhiteSpace(request.Name.Value))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请填写租户名称.");
            if (request.PermissionLimit.HasValue)
            {
                await Uow.RequirePermission(MultiTenantPermission.TenantPermission.Edit);
                if (request.PermissionLimit.Value == null)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请提供租户权限配置或省略该字段.");
                if (!Uow.DbContext.TryEnsureTransaction())
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "修改租户权限需要数据库事务支持.");
                Uow.DbContext.RequireDomainEventSuccess = true;
            }
            var tenant = GetRequiredTenant(request.Code);
            if (request.Name.HasValue && (request.Revision == null || request.Revision != tenant.ReviewRevision))
                throw new BusinessException(GeexExceptionType.Conflict, message: "租户名称已变更, 请刷新后重试.");
            if (request.PermissionLimit.HasValue)
            {
                var change = request.PermissionLimit.Value!;
                var current = TenantPermissionEditor.Read(Uow, tenant);
                if (change.Version != current.Version)
                    throw new BusinessException(GeexExceptionType.Conflict, message: "租户权限或内置角色已变更, 请刷新后重试.");
                using var scope = Uow.GetCurrentTenant()!.Change(tenant.Code);
                var existing = Uow.Query<Role>().InTenant(tenant.Code).ToList();
                var (admin, _) = Role.EnsureBuiltIns(Uow, existing);
                var before = TenantPermissions.Available(tenant);
                tenant.SetPermissionLimit(change);
                await Uow.GetEnforcer().ApplyTenantLimit(tenant, admin.Id, before, cancellationToken);
            }
            if (request.Name.HasValue) tenant.Name = request.Name.Value!;
            return tenant;
        }

        /// <inheritdoc />
        public Task<bool> Handle(SetTenantAvailabilityRequest request, CancellationToken cancellationToken)
        {
            if (!Uow.DbContext.TryEnsureTransaction())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "修改租户可用性需要数据库事务支持.");
            var tenant = GetRequiredTenant(request.Code);
            if (TenantImpact.Read(Uow, tenant).Version != request.Version)
                throw new BusinessException(GeexExceptionType.Conflict, message: "租户状态或影响范围已变化, 请重新核对.");
            tenant.IsEnabled = request.IsEnabled;
            return Task.FromResult(tenant.IsEnabled);
        }

        public Task<bool> Handle(ToggleTenantAvailabilityRequest request, CancellationToken cancellationToken)
        {
            var tenant = GetRequiredTenant(request.Code);
            var impact = TenantImpact.Read(Uow, tenant);
            return Handle(new SetTenantAvailabilityRequest(request.Code, !tenant.IsEnabled, impact.Version), cancellationToken);
        }

        public async Task<ITenant> Handle(SyncExternalTenantRequest request, CancellationToken cancellationToken)
        {
            var tenant = GetRequiredTenant(request.Code);

            return await _externalTenantSyncProvider.SyncAsync(request.Code, tenant, cancellationToken);
        }
    }
}
