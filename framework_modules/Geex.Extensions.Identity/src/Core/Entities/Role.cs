using Geex.Extensions.Identity.Requests;
using System;
using System.Collections.Generic;
using Geex.Validation;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core;
using Geex.Extensions.Authorization.Gql.Types;
using HotChocolate;
using Geex.Extensions.Authorization.Requests;
using Geex.MultiTenant;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Identity.Core.Entities
{
    /// <summary>
    /// role为了方便和string的相互转化, 采用class的形式
    /// </summary>
    public partial class Role : Entity<Role>, ITenantFilteredEntity, IRole
    {
        public string Name { get; private set; }
        public string Code { get; private set; }
        public string? Description { get; set; }

        protected Role()
        {
            ConfigLazyQuery(
                role => role.Users,
                user => GetUserIds().Contains(user.Id),
                roles => user => roles.SelectMany(role => role.GetUserIds()).Contains(user.Id));
        }

        public Role(CreateRoleRequest request, IUnitOfWork uow) : this(request.RoleCode, request.RoleName)
        {
            ValidatePermissions(request.AllowedPermissions);
            uow.Attach(this);
            if (request.AllowedPermissions.HasValue) SetPermissions(request.AllowedPermissions.Value!);
            if (request.IsDefault == true) MakeDefault();
        }

        public Role(string code) : this()
        {
            this.Name = code;
            this.Code = code;
        }

        public Role(string roleCode, string roleName, bool isStatic = false, bool isDefault = false) : this(roleCode)
        {
            this.Name = roleName;
            this.IsStatic = isStatic;
            this.IsDefault = isDefault;
        }

        public IQueryable<IUser> Users => LazyQuery(() => Users);

        private List<string> GetUserIds() =>
            DbContext.ServiceProvider.GetRequiredService<IRbacEnforcer>().GetUsersForRole(Id);

        private TransactionalRoleAssignments Assignments => ServiceProvider.GetRequiredService<TransactionalRoleAssignments>();

        public List<string> Permissions => Assignments.GetRolePermissions(Id);

        private static void ValidatePermissions(Optional<List<AppPermission>?> permissions)
        {
            if (permissions is { HasValue: true, Value: null })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择权限, 清空授权请传空数组.");
        }

        private void SetPermissions(List<AppPermission> permissions) => Assignments.SetPermissions(new AuthorizeRequest
        {
            AuthorizeTargetType = AuthorizeTargetType.Role, Target = Id, AllowedPermissions = permissions
        });

        public string? TenantCode { get; set; }
        public bool IsDefault { get; internal set; }
        public bool IsStatic { get; private set; }
        public bool IsEnabled
        {
            get;
            internal set
            {
                if (field == value) return;
                field = value;
                if (DbContext == null) return;

                DbContext.AfterSave(typeof(Role), () =>
                {
                    ServiceProvider.GetRequiredService<IRbacEnforcer>().Reload();
                    return Task.CompletedTask;
                });
                var users = Uow.Query<IUser>().InTenant(TenantCode).Where(x => x.RoleIds.Contains(Id)).Select(x => x.Id).ToList();
                foreach (var session in Uow.Query<UserSession>().Where(x => users.Contains(x.UserId)).ToList())
                    session.InvalidateAfterSave();
            }
        } = true;

        public void MakeDefault()
        {
            var defaults = Uow.Query<Role>().InTenant(TenantCode).Where(x => x.IsDefault && x.Id != Id);
            foreach (var previous in defaults) previous.IsDefault = false;
            IsDefault = true;
        }

        public override async Task<long> DeleteAsync(CancellationToken cancellation = default)
        {
            if (IsStatic)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "系统内置角色不可删除.");
            if (Uow.Query<IUser>().InTenant(TenantCode).Any(x => x.RoleIds.Contains(Id)) || Users.Any())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "角色仍有成员, 请先移除成员.");
            cancellation.ThrowIfCancellationRequested();
            SetPermissions([]);
            return await base.DeleteAsync(cancellation);
        }

        /// <summary>
        ///     更新角色信息
        /// </summary>
        public void UpdateRole(UpdateRoleRequest request)
        {
            if (IsStatic && (request.Name.HasValue || request.Code.HasValue || request.IsEnabled.HasValue))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "系统内置角色不可改名/改码或启停.");
            if (request.Name.HasValue && string.IsNullOrWhiteSpace(request.Name.Value) ||
                request.Code.HasValue && string.IsNullOrWhiteSpace(request.Code.Value) ||
                request.IsDefault is { HasValue: true, Value: null } ||
                request.IsEnabled is { HasValue: true, Value: null })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "角色名称/编码/状态不能为空.");

            ValidatePermissions(request.AllowedPermissions);
            if (request.Name.HasValue) Name = request.Name.Value!;
            if (request.Code.HasValue) Code = request.Code.Value!;
            if (request.Description.HasValue) Description = request.Description.Value;
            if (request.IsDefault is { HasValue: true, Value: true }) MakeDefault();
            else if (request.IsDefault.HasValue) IsDefault = false;
            if (request.IsEnabled is { HasValue: true, Value: bool isEnabled }) IsEnabled = isEnabled;
            if (request.AllowedPermissions.HasValue) SetPermissions(request.AllowedPermissions.Value!);
        }

        internal void CopyPermissionsFrom(IRole fromRole)
        {
            var permissions = DbContext.ServiceProvider.GetRequiredService<IRbacEnforcer>()
                .GetImplicitPermissionsForUser(fromRole.Id);
            // Casbin 可保存字段通配规则. 复制时保留原值.
            SetPermissions(permissions.Select(value =>
                AppPermission.FromExistedValue(value, noException: true) ?? new AppPermission(value)).ToList());
        }

        public override async Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            var duplicateRole = DbContext.Query<Role>().InTenant(TenantCode)
                .FirstOrDefault(x => x.Code == Code && x.Id != Id);
            if (duplicateRole != default)
            {
                return new ValidationResult($"当前租户[{TenantCode}]下角色重复:{this.Code}, [{this.Id} != {duplicateRole.Id}]");
            }
            return ValidationResult.Success;
        }
    }
}
