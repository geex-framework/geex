using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.MultiTenant.Core.Providers;

using MediatX;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using Geex.Validation;

namespace Geex.Extensions.MultiTenant.Core.Handlers
{
    public class TenantHandler : ICommonHandler<ITenant, Tenant>,
        IRequestHandler<CreateTenantRequest, ITenant>,
        IRequestHandler<EditTenantRequest, ITenant>,
        IRequestHandler<SetTenantAvailabilityRequest, bool>,
        IRequestHandler<SyncExternalTenantRequest, ITenant>
    {

        /// <inheritdoc />
        public IUnitOfWork Uow { get; }
        private readonly IExternalTenantSyncProvider _externalTenantSyncProvider;

        public TenantHandler(IUnitOfWork uow, IExternalTenantSyncProvider externalTenantSyncProvider)
        {
            this.Uow = uow;
            _externalTenantSyncProvider = externalTenantSyncProvider;
        }

        private Tenant GetRequiredTenant(string code) =>
            Uow.Query<Tenant>().FirstOrDefault(x => x.Code == code)
            ?? throw new BusinessException(GeexExceptionType.NotFound, message: $"租户不存在[{code}]");

        /// <inheritdoc />
        public async Task<ITenant> Handle(CreateTenantRequest request, CancellationToken cancellationToken)
        {
            if (request.Initialization is not { } initialization)
                return Uow.Create(request);

            if (string.IsNullOrWhiteSpace(initialization.AdminUsername) ||
                string.IsNullOrWhiteSpace(initialization.Password) ||
                initialization.AllowedPermissions is not { Count: > 0 })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请填写管理员账号和初始密码并选择权限.");

            var currentUser = Uow.GetCurrentUser();
            if (string.IsNullOrEmpty(currentUser.UserId))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请登录后初始化租户.");
            var available = (await Uow.Request(new GetSubjectPermissionsRequest(currentUser.UserId), cancellationToken)).ToHashSet();
            var selected = initialization.AllowedPermissions.Distinct().ToList();
            if (selected.Any(permission => !available.Contains(permission.Value)))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "只能授予当前账号已有的权限.");

            if (!Uow.DbContext.SupportTransaction)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "租户初始化需要数据库事务支持.");
            Uow.DbContext.RequireDomainEventSuccess = true;
            if (!Uow.DbContext.Session.IsInTransaction)
                Uow.DbContext.Session.StartTransaction();

            var tenant = Uow.Create(request);
            // 在进入租户和创建关联对象前报告租户自身的校验错误.
            var validation = await tenant.Validate(cancellationToken);
            if (validation != ValidationResult.Success)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: validation.ErrorMessage);

            using var scope = Uow.GetCurrentTenant()!.Change(tenant.Code);
            var org = await Uow.Request(new CreateOrgRequest { Code = "root", Name = tenant.Name }, cancellationToken);
            // The administrator role is assigned only to the named account, never to subsequent registrations.
            var role = await Uow.Request(new CreateRoleRequest { RoleCode = "admin", RoleName = "租户管理员" }, cancellationToken);
            await Uow.Request(new CreateUserRequest
            {
                Username = initialization.AdminUsername.Trim(),
                Nickname = initialization.AdminUsername.Trim(),
                Password = initialization.Password,
                RoleIds = [role.Id],
                OrgCodes = [org.Code]
            }, cancellationToken);
            await Uow.Request(new AuthorizeRequest
            {
                AuthorizeTargetType = AuthorizeTargetType.Role,
                Target = role.Id,
                AllowedPermissions = selected
            }, cancellationToken);
            return tenant;
        }

        /// <inheritdoc />
        public async Task<ITenant> Handle(EditTenantRequest request, CancellationToken cancellationToken)
        {
            var tenant = GetRequiredTenant(request.Code);
            tenant.Name = request.Name;
            return tenant;
        }

        /// <inheritdoc />
        public Task<bool> Handle(SetTenantAvailabilityRequest request, CancellationToken cancellationToken)
        {
            var tenant = GetRequiredTenant(request.Code);
            tenant.IsEnabled = request.IsEnabled;
            return Task.FromResult(tenant.IsEnabled);
        }

        public async Task<ITenant> Handle(SyncExternalTenantRequest request, CancellationToken cancellationToken)
        {
            var tenant = GetRequiredTenant(request.Code);

            return await _externalTenantSyncProvider.SyncAsync(request.Code, tenant, cancellationToken);
        }
    }
}
