using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Geex.Extensions.MultiTenant.Api;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.Gql.Types;
using Geex.MultiTenant;
using Geex.Requests;
using HotChocolate;
using HotChocolate.Types;

namespace Geex.Extensions.MultiTenant.Gql.Schemas
{
    [HotChocolate.GraphQLName(nameof(CreateTenantRequest))]
    public sealed record CreateTenantInput(string Code, string Name, JsonNode? ExternalInfo,
        TenantInitialization? Initialization, Optional<List<AppPermission>?> AllowedPermissions);

    public sealed record TenantCheckResult(string Code, string Name, bool IsEnabled);

    public sealed class TenantMutation : MutationExtension<TenantMutation>
    {
        private readonly IUnitOfWork _uow;
        private readonly LegacyIdentityBehaviorOptions? _legacyIdentityBehavior;

        public TenantMutation(IUnitOfWork uow, LegacyIdentityBehaviorOptions? legacyIdentityBehavior = null)
        {
            _uow = uow;
            _legacyIdentityBehavior = legacyIdentityBehavior;
        }

        protected override void Configure(IObjectTypeDescriptor<TenantMutation> descriptor)
        {
            descriptor.Field(x => x.SetTenantAvailability(default)).Authorize(MultiTenantPermission.TenantPermission.Edit);
            descriptor.Field(x => x.CreateTenant(default)).Authorize(MultiTenantPermission.TenantPermission.Create);
            descriptor.Field(x => x.EditTenant(default)).Authorize(MultiTenantPermission.TenantPermission.Edit);
            descriptor.Field(x => x.CheckTenant(default!)).AllowAnonymous();
            base.Configure(descriptor);
            if (_legacyIdentityBehavior?.Enabled == true)
                descriptor.Field(x => x.ToggleTenantAvailability(default)).Authorize(MultiTenantPermission.TenantPermission.Edit);
            else
                descriptor.Ignore(x => x.ToggleTenantAvailability(default));
        }

        public async Task<ITenant> CreateTenant(CreateTenantInput request)
        {
            var tenant = new CreateTenantRequest
            {
                Code = request.Code, Name = request.Name, ExternalInfo = request.ExternalInfo,
                AllowedPermissions = request.AllowedPermissions
            };
            return request.Initialization is { } initialization
                ? await _uow.Request(new ProvisionTenantRequest(tenant, initialization))
                : _uow.Create(tenant);
        }

        /// <summary>
        /// 编辑Tenant
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        public async Task<ITenant> EditTenant(EditTenantRequest request) => await _uow.Request(request);

        /// <summary>
        /// 设置租户可用状态
        /// </summary>
        /// <returns>当前租户的可用性</returns>
        public Task<bool> SetTenantAvailability(SetTenantAvailabilityRequest request) => _uow.Request(request);

        /// <summary>旧 PIMS 切换入口；V11 默认宿主不暴露该字段。</summary>
        public Task<bool> ToggleTenantAvailability(ToggleTenantAvailabilityRequest request) => _uow.Request(request);

        /// <summary>
        /// 校验Tenant可用性
        /// </summary>
        /// <returns></returns>
        public async Task<TenantCheckResult?> CheckTenant(string code)
        {
            var result = (await _uow.Request(new QueryRequest<ITenant>(x => x.Code == code))).FirstOrDefault();
            if (result is not null && result is not { ExternalInfo: null })
            {
                result = await _uow.Request(new SyncExternalTenantRequest(code));
            }
            return result == null ? null : new TenantCheckResult(result.Code, result.Name, result.IsEnabled);
        }
    }
}
