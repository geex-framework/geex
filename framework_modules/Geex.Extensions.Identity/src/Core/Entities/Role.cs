using Geex.Extensions.Identity.Requests;
using System;
using System.Collections.Generic;
using Geex.Validation;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Gql.Types;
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
        public string Name { get; set; }
        public string Code { get; set; }
        public string? Description { get; set; }

        protected Role()
        {
            ConfigLazyQuery(
                role => role.Users,
                user => GetUserIds().Contains(user.Id),
                roles => user => roles.SelectMany(role => role.GetUserIds()).Contains(user.Id));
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

        public List<string> Permissions => DbContext.ServiceProvider.GetService<IUnitOfWork>().Request(new GetSubjectPermissionsRequest(this.Id)).Result.ToList();

        public string? TenantCode { get; set; }
        public bool IsDefault { get; set; }
        public bool IsStatic { get; set; }
        public bool IsEnabled
        {
            get;
            set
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

        internal void MakeDefault()
        {
            var defaults = Uow.Query<IRole>().InTenant(TenantCode).Where(x => x.IsDefault && x.Id != Id);
            foreach (var previous in defaults) previous.IsDefault = false;
            IsDefault = true;
        }

        public override async Task<long> DeleteAsync(CancellationToken cancellation = default)
        {
            if (Uow.Query<IUser>().InTenant(TenantCode).Any(x => x.RoleIds.Contains(Id)) || Users.Any())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "角色仍有成员, 请先移除成员.");
            await Uow.Request(new AuthorizeRequest
            {
                AuthorizeTargetType = AuthorizeTargetType.Role, Target = Id, AllowedPermissions = []
            }, cancellation);
            return await base.DeleteAsync(cancellation);
        }

        /// <summary>
        ///     更新角色信息
        /// </summary>
        public void UpdateRole(UpdateRoleRequest request)
        {
            if (request.Name.HasValue && string.IsNullOrWhiteSpace(request.Name.Value) ||
                request.Code.HasValue && string.IsNullOrWhiteSpace(request.Code.Value) ||
                request.IsDefault is { HasValue: true, Value: null } ||
                request.IsStatic is { HasValue: true, Value: null } ||
                request.IsEnabled is { HasValue: true, Value: null })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "角色名称/编码/状态不能为空.");

            if (request.Name.HasValue) Name = request.Name.Value!;
            if (request.Code.HasValue) Code = request.Code.Value!;
            if (request.Description.HasValue) Description = request.Description.Value;
            if (request.IsDefault is { HasValue: true, Value: true }) MakeDefault();
            else if (request.IsDefault.HasValue) IsDefault = false;
            if (request.IsStatic is { HasValue: true, Value: bool isStatic }) IsStatic = isStatic;
            if (request.IsEnabled is { HasValue: true, Value: bool isEnabled }) IsEnabled = isEnabled;
        }

        /// <summary>
        ///     复制角色权限
        /// </summary>
        /// <param name="fromRole">源角色</param>
        public void CopyPermissionsFrom(IRole fromRole)
            => CopyPermissionsFromAsync(fromRole, default).GetAwaiter().GetResult();

        internal Task CopyPermissionsFromAsync(IRole fromRole, CancellationToken cancellationToken)
        {
            var permissions = DbContext.ServiceProvider.GetRequiredService<IRbacEnforcer>()
                .GetImplicitPermissionsForUser(fromRole.Id);
            return Uow.Request(new AuthorizeRequest
            {
                AuthorizeTargetType = AuthorizeTargetType.Role,
                Target = Id,
                // Casbin 可保存字段通配规则. 复制这些规则时保留原值, 避免注册新的可选权限.
                AllowedPermissions = permissions.Select(value =>
                    AppPermission.FromExistedValue(value, noException: true) ?? new AppPermission(value)).ToList()
            }, cancellationToken);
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
