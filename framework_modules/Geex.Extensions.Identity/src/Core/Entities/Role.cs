using Geex.Extensions.Identity.Requests;
using System;
using System.Collections.Generic;
using Geex.Validation;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core;
using Geex.Extensions.Authorization.Gql.Types;
using HotChocolate;
using Geex.Extensions.Authorization.Requests;
using Geex.MultiTenant;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.Identity.Core.Entities
{
    /// <summary>
    /// role为了方便和string的相互转化, 采用class的形式
    /// </summary>
    public partial class Role : Entity<Role>, IRole, ITenantImpactMember
    {
        public string Revision { get; set => field = value ?? ""; } = "";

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
            // Attach 会登记创建事件. 在此之前按即将分配的租户核对默认选择和权限上限.
            var tenant = uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            var applyDefault = request.IsDefault == true
                ? PrepareReviewedDefault(uow, true, request.DefaultRoleRevision, tenant) : null;
            if (request.AllowedPermissions is { HasValue: true, Value: { } grants })
                PermissionScope.ForTenant(uow, tenant).Require(grants.Select(x => x.Value));
            uow.Attach(this);
            if (request.AllowedPermissions.HasValue) SetLifecyclePermissions(request.AllowedPermissions.Value!);
            applyDefault?.Invoke();
        }

        public Role(string code) : this(code, code) { }

        public Role(string roleCode, string roleName, bool isStatic = false) : this()
        {
            EnsureIdentity(roleCode, roleName);
            this.Code = roleCode;
            this.Name = roleName;
            this.IsStatic = isStatic;
        }

        public IQueryable<IUser> Users => LazyQuery(() => Users);

        private List<string> GetUserIds() => Uow.GetEnforcer().GetUsersForRole(Id);

        public List<string> Permissions => Uow.GetEnforcer().GetRolePermissions(this);

        private static string? CodeError(string? code) =>
            string.IsNullOrWhiteSpace(code) ? "角色编码不能为空." : null;

        private static string? IdentityError(string? code, string? name) =>
            CodeError(code) ?? (string.IsNullOrWhiteSpace(name) ? "角色名称不能为空." : null);

        internal static void EnsureCode(string? code)
        {
            if (CodeError(code) is { } error)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: error);
        }

        private static void EnsureIdentity(string? code, string? name)
        {
            if (IdentityError(code, name) is { } error)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: error);
        }

        private static void ValidatePermissions(Optional<List<AppPermission>?> permissions)
        {
            if (permissions is { HasValue: true, Value: null })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择权限, 清空授权请传空数组.");
        }

        // Creation and deletion own the whole role, with no separate permission review.
        private void SetLifecyclePermissions(List<AppPermission> permissions) =>
            SetPermissions(permissions, Uow.GetEnforcer().ReadRoleGrants(Id).Revision);

        private void SetPermissions(List<AppPermission> permissions, string revision) => Uow.GetEnforcer().SetPermissions(new AuthorizeRequest
        {
            AuthorizeTargetType = AuthorizeTargetType.Role, Target = Id, AllowedPermissions = permissions, PermissionRevision = revision
        });

        // MongoDB 的唯一索引区分空串和 null, 宿主角色统一写入空串.
        public string? TenantCode { get; set => field = value ?? string.Empty; } = string.Empty;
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

                var users = Uow.Query<IUser>().InTenant(TenantCode).Where(x => x.RoleIds.Contains(Id)).Select(x => x.Id).ToList();
                Uow.GetEnforcer().RoleAvailabilityChanged(users);
            }
        } = true;

        public void MakeDefault() => DefaultRoleSelection.Prepare(this.RequireTracked(), this, true)?.Invoke();

        internal void SetReviewedDefault(bool selected, string? revision) =>
            PrepareReviewedDefault(Uow, selected, revision)?.Invoke();

        private Action? PrepareReviewedDefault(IUnitOfWork work, bool selected, string? revision, string? newRoleTenant = null)
        {
            if (revision == null)
                throw new WriteConflictException(WriteConflictReason.RevisionChanged, "请先读取默认角色.");
            return DefaultRoleSelection.Prepare(work, this, selected, revision, newRoleTenant);
        }

        public override async Task<long> DeleteAsync(CancellationToken cancellation = default)
        {
            if (IsStatic)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "系统内置角色不可删除.");
            cancellation.ThrowIfCancellationRequested();
            var work = this.RequireTracked();
            if (DbContext.SupportTransaction && !DbContext.Session.IsInTransaction) DbContext.Session.StartTransaction();
            if (work.Query<IUser>().InTenant(TenantCode).Any(x => x.RoleIds.Contains(Id)) || Users.Any())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "角色仍有成员, 请先移除成员.");
            DefaultRoleSelection.Prepare(work, this, false)?.Invoke();
            SetLifecyclePermissions([]);
            work.MarkTenantImpactChanged(TenantCode);
            return await base.DeleteAsync(cancellation);
        }

        /// <summary>
        ///     更新角色信息
        /// </summary>
        public void UpdateRole(UpdateRoleRequest request)
        {
            if (request.Id != Id)
                throw new WriteConflictException(WriteConflictReason.SelectionChanged, "编辑对象与所选角色不一致, 请重新选择.");
            this.RequireRevision(request.Revision);
            if (IsStatic && (request.Name.HasValue || request.Code.HasValue || request.IsEnabled.HasValue))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "系统内置角色不可改名/改码或启停.");
            EnsureIdentity(request.Code.HasValue ? request.Code.Value : Code, request.Name.HasValue ? request.Name.Value : Name);
            if (request.IsDefault is { HasValue: true, Value: null } ||
                request.IsEnabled is { HasValue: true, Value: null })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "角色状态不能为空.");

            ValidatePermissions(request.AllowedPermissions);
            var work = this.RequireTracked();
            var applyDefault = request.IsDefault.HasValue
                ? PrepareReviewedDefault(work, request.IsDefault.Value == true, request.DefaultRoleRevision) : null;
            if (request.AllowedPermissions.HasValue)
                SetPermissions(request.AllowedPermissions.Value!, request.PermissionRevision ??
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请先预览角色授权变更."));
            if (request.Name.HasValue) Name = request.Name.Value!;
            if (request.Code.HasValue) Code = request.Code.Value!;
            if (request.Description.HasValue) Description = request.Description.Value;
            applyDefault?.Invoke();
            if (request.IsEnabled is { HasValue: true, Value: bool isEnabled }) IsEnabled = isEnabled;
        }

        internal void CopyPermissionsFrom(IRole fromRole) =>
            Uow.GetEnforcer().CopyRolePermissions(fromRole.Id, Id);

        public override async Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            if (IdentityError(Code, Name) is { } error)
                return new ValidationResult(error);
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
