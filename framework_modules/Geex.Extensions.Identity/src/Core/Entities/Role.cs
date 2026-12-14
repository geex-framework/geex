using Geex.Extensions.Identity.Requests;
using System;
using System.Collections.Generic;
using Geex.Validation;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authorization;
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
        public bool IsEnabled { get; set; } = true;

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
            if (request.IsDefault is { HasValue: true, Value: bool isDefault }) IsDefault = isDefault;
            if (request.IsStatic is { HasValue: true, Value: bool isStatic }) IsStatic = isStatic;
            if (request.IsEnabled is { HasValue: true, Value: bool isEnabled }) IsEnabled = isEnabled;
        }

        /// <summary>
        ///     复制角色权限
        /// </summary>
        /// <param name="fromRole">源角色</param>
        public void CopyPermissionsFrom(IRole fromRole)
        {
            var enforcer = DbContext.ServiceProvider.GetService<IRbacEnforcer>();
            if (enforcer == null) return;

            // 获取源角色的权限
            var permissions = enforcer.GetImplicitPermissionsForUser(fromRole.Id);

            // 清除当前角色的权限并设置新权限
            enforcer.SetPermissionsAsync(this.Id, permissions).Wait();
        }

        public override async Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            var duplicateRole = this.DbContext.Query<Role>()
                .FirstOrDefault(x => x.Code == this.Code && x.TenantCode == this.TenantCode && x.Id != this.Id);
            if (duplicateRole != default)
            {
                return new ValidationResult($"当前租户[{this.ServiceProvider.GetService<ICurrentTenant>()?.Code}]下角色重复:{this.Code}, [{this.Id} != {duplicateRole.Id}]");
            }
            return ValidationResult.Success;
        }
    }
}
