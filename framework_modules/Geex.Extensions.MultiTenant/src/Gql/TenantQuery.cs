using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.MultiTenant.Api;
using Geex.Extensions.MultiTenant.Core;
using Geex.Gql.Types;
using Geex.MultiTenant;
using Geex.Requests;
using HotChocolate.Types;

namespace Geex.Extensions.MultiTenant.Gql.Schemas
{
    public sealed record TenantImpact(bool IsEnabled, int UserCount, int EnabledUserCount, int OrgCount, int RoleCount);

    public sealed class TenantQuery : QueryExtension<TenantQuery>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<TenantQuery> descriptor)
        {
            descriptor.Field(x => x.Tenant(default!)).Authorize(MultiTenantPermission.TenantPermission.Query);
            descriptor.Field(x => x.Tenants())
                .UseOffsetPaging()
                .UseFiltering<ITenant>(x =>
                {
                    x.BindFieldsExplicitly();
                    x.Field(y => y.Code);
                    x.Field(y => y.Name);
                    x.Field(y => y.IsEnabled);
                })
                .Authorize(MultiTenantPermission.TenantPermission.Query);
            descriptor.Field(x => x.TenantImpact(default!)).Authorize(MultiTenantPermission.TenantPermission.Edit);
            base.Configure(descriptor);
        }
        private readonly IUnitOfWork _uow;

        public TenantQuery(IUnitOfWork uow)
        {
            this._uow = uow;
        }

        /// <summary>
        /// 列表获取Tenant
        /// </summary>
        /// <returns></returns>
        public async Task<IQueryable<ITenant>> Tenants()
        {
            var result = await _uow.Request(new QueryRequest<ITenant>());
            return result;
        }

        public async Task<TenantPermissionEditor> TenantPermissionOptions(string? code)
        {
            await _uow.RequirePermission(code == null
                ? MultiTenantPermission.TenantPermission.Create : MultiTenantPermission.TenantPermission.Edit);
            var tenant = code == null ? null : _uow.Query<Tenant>().FirstOrDefault(x => x.Code == code)
                ?? throw new BusinessException(GeexExceptionType.NotFound, message: $"租户不存在[{code}]");
            return TenantPermissionEditor.Read(_uow, tenant);
        }

        public TenantImpact TenantImpact(string code)
        {
            var tenant = _uow.Query<ITenant>().FirstOrDefault(x => x.Code == code)
                ?? throw new BusinessException(GeexExceptionType.NotFound, message: $"租户不存在[{code}]");
            using var scope = _uow.GetCurrentTenant()!.Change(tenant.Code);
            var users = _uow.Query<IUser>().Where(x => x.TenantCode == code);
            return new TenantImpact(tenant.IsEnabled, users.Count(), users.Count(x => x.IsEnable),
                _uow.Query<IOrg>().Count(x => x.TenantCode == code),
                _uow.Query<IRole>().Count(x => x.TenantCode == code));
        }

        /// <summary>
        /// 按编码获取Tenant
        /// </summary>
        public async Task<ITenant?> Tenant(string code)
        {
            return (await _uow.Request(new QueryRequest<ITenant>(x => x.Code == code))).FirstOrDefault();
        }
    }
}
