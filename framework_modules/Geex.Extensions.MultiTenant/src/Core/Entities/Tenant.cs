using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Requests.MultiTenant;
using MongoDB.Entities;
using MongoDB.Entities.Interceptors;
using Geex.MultiTenant;
using Geex.Storage;
using Geex.Validation;

namespace Geex.Extensions.MultiTenant.Core.Aggregates.Tenants
{
    public partial class Tenant : Entity<Tenant>, ITenant, ISaveIntercepted
    {
        internal const string DuplicateCodeMessage = "租户编码已存在";

        internal Tenant(string code, string name)
        {
            Code = code;
            Name = name;
            IsEnabled = true;
        }

        public Tenant(CreateTenantRequest request, IUnitOfWork uow) : this(request.Code, request.Name)
        {
            if (request.AllowedPermissions is { HasValue: true, Value: null })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择权限, 关闭全部权限请传空数组.");
            if (!uow.DbContext.SupportTransaction)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "创建租户及内置角色需要数据库事务支持.");
            var selected = request.AllowedPermissions.HasValue
                ? TenantPermissions.Select(request.AllowedPermissions.Value!) : TenantPermissions.Catalog;
            PermissionLimit = selected.Select(p => p.Value).ToArray();
            ExternalInfo = request.ExternalInfo;
            uow.DbContext.RequireDomainEventSuccess = true;
            uow.Attach(this);
            using var tenant = uow.GetCurrentTenant()!.Change(Code);
            var (admin, _) = Role.EnsureBuiltIns(uow, []);
            admin.UpdateRole(new UpdateRoleRequest { Id = admin.Id, AllowedPermissions = selected });
        }

        [HotChocolate.GraphQLIgnore]
        public string Revision { get; set; } = "";

        [HotChocolate.GraphQLIgnore]
        public string[]? PermissionLimit { get; private set; }

        internal void SetPermissionLimit(TenantPermissionChange change)
        {
            PermissionLimit = TenantPermissions.Select(change.AllowedPermissions).Select(p => p.Value).ToArray();
        }

        public string Code { get; set; }
        public string Name { get; set; }
        public bool IsEnabled
        {
            get;
            set
            {
                if (field != value && DbContext != null)
                    SessionStamp = Guid.NewGuid().ToString("N");
                field = value;
            }
        }
        public JsonNode? ExternalInfo { get; set; }

        [HotChocolate.GraphQLIgnore]
        public string? SessionStamp { get; private set; }

        // Check the parent before validation of its dependent roles, independent of tracking order.
        Task ISaveIntercepted.InterceptOnSave(IEntityBase originalValue)
        {
            if (originalValue == null) EnsureNewCode();
            return Task.CompletedTask;
        }

        internal void EnsureNewCode()
        {
            if (Uow.Query<Tenant>().Any(x => x.Code == Code && x.Id != Id))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: DuplicateCodeMessage);
        }

        public override Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            if (string.IsNullOrWhiteSpace(Code))
                return Task.FromResult(new ValidationResult("Invalid tenant code", [nameof(Code)]));

            if (string.IsNullOrWhiteSpace(Name))
                return Task.FromResult(new ValidationResult("Invalid tenant name", [nameof(Name)]));

            return Task.FromResult(ValidationResult.Success);
        }
    }
}
