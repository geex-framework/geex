using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.Identity.Core;
using Geex.Extensions.Identity.Requests;
using Geex.Gql.Attributes;
using Geex.MultiTenant;
using Geex.Storage;
using Geex.Validation;

using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Entities;

namespace Geex.Extensions.Identity.Core.Entities
{
    public partial class User : Entity<User>, IUser, ITenantImpactMember
    {
        private bool _legacyOrgAssignment;
        public string Revision { get; set => field = value ?? ""; } = "";

        [JsonConstructor]
        protected User()
        {
            IsEnable = true;
            ConfigLazyQuery(x => x.AvatarFile, blob => blob.Id == AvatarFileId, users => blob => users.SelectList(x => x.AvatarFileId).Contains(blob.Id));
            ConfigLazyQuery(x => x.Logins, el => el.UserId == Id, users => el => users.SelectList(x => x.Id).Contains(el.UserId));
            ConfigLazyQuery(x => x.Orgs,
                org => OrgCodes.Contains(org.Code) && (org.TenantCode ?? "") == (TenantCode ?? ""),
                users => org => users.SelectMany(x => x.OrgCodes).Contains(org.Code)
                    && users.Select(x => x.TenantCode ?? "").Contains(org.TenantCode ?? ""));
            // 角色导航批量加载：usersCache/会话恢复等全量用户查询的 roleNames 解析曾是每用户一次 Role 查询（N+1），
            // 与 Orgs 同口径改批量后整批只发一次 Role 查询，租户条件与 V11 InTenant(TenantCode) 谓词对齐。
            ConfigLazyQuery(x => x.Roles,
                role => RoleIds.Contains(role.Id) && (role.TenantCode ?? "") == (TenantCode ?? ""),
                users => role => users.SelectMany(x => x.RoleIds).Contains(role.Id)
                    && users.Select(x => x.TenantCode ?? "").Contains(role.TenantCode ?? ""));
        }

        public User(CreateUserRequest request, IUnitOfWork uow) : this()
        {
            CheckReservedUsername(request.Username);
            Initialize(request, uow);
        }

        internal static void InitializeHostAdministrator(CreateUserRequest request, IUnitOfWork uow)
        {
            var admin = new User();
            admin.Initialize(request with { Username = GeexConstants.SuperAdminName }, uow);
            // Attach 依据空 ID 识别新实体, 完成跟踪后才能分配固定 ID.
            admin.Id = GeexConstants.SuperAdminId;
        }

        private void Initialize(CreateUserRequest request, IUnitOfWork uow)
        {
            ApplyCreation(request, uow.ServiceProvider.GetRequiredService<IUserCreationValidator>());
            var tenant = uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            var roles = uow.RequireRoles(tenant, request.RoleIds ?? []);
            var orgs = uow.RequireSelectedOrganizations(tenant, request.Organizations ?? []);
            if (request.DeactivationDate != null)
                ScheduleDeactivation(request.DeactivationDate, uow.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow());
            Password = HashPassword(uow.ServiceProvider, request.Password);
            uow.Attach(this);
            UsernameScope = TenantCode ?? string.Empty;
            if (roles.Count > 0) ApplyValidatedRoles(roles);
            if (orgs.Count > 0) ApplyValidatedOrgs(orgs);
            if (request.OrgCodes is { Count: > 0 } legacyOrgCodes)
            {
                ApplyLegacyOrgCodes(OrgCodes.Concat(legacyOrgCodes));
            }
        }

        public override async Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            // 保留历史缺键记录的兼容策略, 仅在已有索引键时同步归属.
            if (UsernameScope != null) UsernameScope = TenantCode ?? string.Empty;
            // 创建预检后, 另一笔注册可能已提交. 已有用户名不限制后续的手机号变更.
            if (ModifiedOn != default || !Username.IsValidPhoneNumber()) return ValidationResult.Success;
            var filter = Builders<User>.Filter.Where(TenantScope.For<User>(TenantCode)) &
                         Builders<User>.Filter.Where(u => u.Id != Id && u.PhoneNumber == Username);
            return await DbContext.Collection<User>().Find(DbContext.Session, filter).AnyAsync(cancellation)
                ? new ValidationResult(IUserCreationValidator.UsernameUsedByPhone, [nameof(Username)])
                : ValidationResult.Success;
        }

        internal static void CheckReservedUsername(string username)
        {
            if (username is GeexConstants.SuperAdminId or GeexConstants.SuperAdminName)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户名不能使用宿主管理员的保留登录标识.");
        }

        internal static void ValidateCreation(CreateUserRequest request, IUserCreationValidator validator)
        {
            CheckReservedUsername(request.Username);
            new User().ApplyCreation(request, validator);
        }

        private void ApplyCreation(CreateUserRequest request, IUserCreationValidator validator)
        {
            this.Username = request.Username;
            this.Email = request.Email;
            this.PhoneNumber = request.PhoneNumber;
            this.Nickname = request.Nickname;
            this.AvatarFileId = request.AvatarFileId;
            Claims = request.Claims?.ToList() ?? [];
            this.IsEnable = request.IsEnable;
            validator.Check(this);
        }
        /// <summary>
        /// 注意：此处的 Password 是经过二次哈希处理的密码，前端会单独将密码进行哈希处理后传入, 数据库存储值为二次加盐哈希后的值。
        /// </summary>
        public string Password { get; internal set; }
        public string? TenantCode { get; set => field = value ?? string.Empty; } = string.Empty;

        private Dictionary<string, RevisionTarget>? _selectedOrganizations;

        internal void AddOrg(Org entity)
        {
            if (!OrgCodes.Contains(entity.Code))
                ApplyValidatedOrgs([.. OrgCodes, entity.Code], entity);
        }

        internal void ReplaceOrgCodes(IReadOnlyDictionary<string, Org> moved)
        {
            var codes = OrgCodes.Select(code => moved.TryGetValue(code, out var org) ? org.Code : code).Distinct().ToList();
            ApplyValidatedOrgs(codes, OrgCodes.Where(moved.ContainsKey).Select(code => moved[code]));
        }

        public Task AssignOrgs(params IEnumerable<string> orgs)
        {
            if (ServiceProvider?.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true)
            {
                this.RequireTracked();
                ApplyLegacyOrgCodes(orgs);
                return Task.CompletedTask;
            }
            ApplyValidatedOrgs(this.RequireTracked().RequireOrganizations(TenantCode, orgs));
            return Task.CompletedTask;
        }

        internal void ApplyLegacyOrgCodes(IEnumerable<string> codes)
        {
            OrgCodes = codes.Distinct().ToImmutableArray();
            _legacyOrgAssignment = true;
        }

        internal void ApplyValidatedOrgs(List<Org> organizations) =>
            ApplyValidatedOrgs(organizations.Select(org => org.Code).ToList(), organizations);

        internal void ApplyValidatedOrgs(List<string> codes, params IEnumerable<Org> selected)
        {
            if (OrgCodes.SequenceEqual(codes)) return;
            foreach (var org in selected)
                (_selectedOrganizations ??= [])[org.Code] = new(org.Id, org.Revision);
            OrgCodes = codes;
        }

        internal void CheckOrganizationChanges(IUser? before)
        {
            var previous = before?.OrgCodes ?? [];
            if (previous.SequenceEqual(OrgCodes)) return;
            // 改码时查不到尚未提交的新成员. 只让最终新增的关系与所选组织的改码/删除竞争版本.
            foreach (var code in OrgCodes.Except(previous))
            {
                if (_selectedOrganizations == null || !_selectedOrganizations.TryGetValue(code, out var target))
                {
                    if (_legacyOrgAssignment) continue;
                    throw TenantRelations.SelectionChanged();
                }
                var org = DbContext.MemoryDataCache.Get<Org>(target.Id);
                if (org == null || org.Code != code || (org.TenantCode ?? "") != (TenantCode ?? ""))
                    throw TenantRelations.SelectionChanged();
                org.RequireRevision(target.Revision ?? org.Revision ?? "");
                org.MarkRevisionChanged();
            }
            AddDomainEvent(new UserOrgChangedEvent(Id, [.. OrgCodes]) { TenantCode = TenantCode ?? string.Empty });
        }

        public Task AssignRoles(params IEnumerable<string> roles)
        {
            ApplyValidatedRoles(this.RequireTracked().RequireRoles(TenantCode, roles));
            return Task.CompletedTask;
        }

        private IReadOnlyList<RevisionTarget> _selectedRoles = [];

        internal void ApplyValidatedRoles(IReadOnlyList<RevisionTarget> roles)
        {
            var ids = roles.Select(x => x.Id).ToImmutableArray();
            Uow.GetEnforcer().SetRoles(Id, ids);
            _selectedRoles = roles;
            RoleIds = ids;
        }

        internal HashSet<string>? CheckRoleChanges(IUser? before)
        {
            var previous = before?.RoleIds ?? [];
            if (previous.SequenceEqual(RoleIds)) return null;
            var changed = new HashSet<string>(previous);
            changed.SymmetricExceptWith(RoleIds);
            // 新成员可能尚未出现在删除角色的检查中. 只让最终新增的关系按选取时的角色版本参与提交.
            foreach (var target in _selectedRoles)
            {
                if (!changed.Contains(target.Id)) continue;
                var role = DbContext.MemoryDataCache.Get<Role>(target.Id);
                var legacyRoleAssignment = ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true;
                if (role == null || (!legacyRoleAssignment && (role.TenantCode ?? "") != (TenantCode ?? "")))
                    throw new WriteConflictException(WriteConflictReason.SelectionChanged, "所选角色已变化, 请刷新后重新选择.");
                role.RequireRevision(target.Revision ?? role.Revision ?? "");
                role.MarkRevisionChanged();
            }
            return changed;
        }

        internal static void CheckContacts(IQueryable<User> users, string? email, string? phone)
        {
            if (!string.IsNullOrEmpty(phone) && !phone.IsValidPhoneNumber())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "手机号格式无效.");
            if (!string.IsNullOrEmpty(email) && !email.IsValidEmail())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "邮箱格式无效.");
            if (!string.IsNullOrEmpty(email) && users.Any(x => x.Email == email))
                throw new WriteConflictException(WriteConflictReason.DuplicateValue, "邮箱已存在.", "email");
            if (!string.IsNullOrEmpty(phone) && users.Any(x => x.PhoneNumber == phone))
                throw new WriteConflictException(WriteConflictReason.DuplicateValue, "手机号已存在.", "phoneNumber");
        }

        public async Task EditAsync(EditUserRequest request, CancellationToken cancellationToken = default)
        {
            var work = this.RequireTracked();
            // pims 兼容：旧调用不传 Revision 时取当前用户版本（保存期仍有乐观锁兜底）。
            this.RequireRevision(request.Id, request.Revision ?? this.Revision ?? "");
            var history = ServiceProvider.GetRequiredService<UserChangeHistory>();
            var before = history.Capture(this);
            var now = ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
            var legacyNullsPreserve = ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true;
            if (!legacyNullsPreserve && (request.IsEnable is { HasValue: true, Value: null } ||
                request.Claims is { HasValue: true, Value: null } ||
                request.RoleIds is { HasValue: true, Value: null } ||
                request.Organizations is { HasValue: true, Value: null } ||
                request.OrgCodes is { HasValue: true, Value: null }))
                throw new BusinessException(GeexExceptionType.ValidationFailed,
                    message: "启用状态/声明/角色/组织不能为 null, 清空集合请传 [].");

            var isEnable = request.IsEnable;
            var claims = request.Claims;
            var roleIds = request.RoleIds;
            var organizationInput = request.Organizations;
            var organizationCodes = request.OrgCodes;
            if (legacyNullsPreserve)
            {
                if (isEnable is { HasValue: true, Value: null }) isEnable = default;
                if (claims is { HasValue: true, Value: null }) claims = default;
                if (roleIds is { HasValue: true, Value: null }) roleIds = default;
                if (organizationInput is { HasValue: true, Value: null }) organizationInput = default;
                if (organizationCodes is { HasValue: true, Value: null }) organizationCodes = default;
            }

            var email = request.Email.HasValue && request.Email.Value != Email ? request.Email.Value : null;
            var phone = request.PhoneNumber.HasValue && request.PhoneNumber.Value != PhoneNumber ? request.PhoneNumber.Value : null;
            if (email != null || phone != null)
                CheckContacts(work.Query<User>().InTenant(TenantCode).Where(x => x.Id != Id), email, phone);

            var organizations = organizationInput.HasValue
                ? work.RequireSelectedOrganizations(TenantCode, organizationInput.Value!)
                : organizationCodes.HasValue ? work.RequireOrganizations(TenantCode, organizationCodes.Value!) : null;
            var roles = roleIds.HasValue ? work.RequireRoles(TenantCode, roleIds.Value!) : null;
            var enabled = isEnable.HasValue ? isEnable.Value!.Value : IsEnable;
            if (!enabled || request.DeactivationDate.HasValue)
                ScheduleDeactivation(enabled ? request.DeactivationDate.Value : null, now, enabled);

            if (claims.HasValue) Claims = [.. claims.Value!];
            if (request.AvatarFileId.HasValue) AvatarFileId = request.AvatarFileId.Value;
            if (request.Email.HasValue) Email = request.Email.Value;
            if (request.PhoneNumber.HasValue) PhoneNumber = request.PhoneNumber.Value;
            if (request.Nickname.HasValue) Nickname = request.Nickname.Value;
            if (enabled != IsEnable)
            {
                IsEnable = enabled;
                await RevokeTrackedSessionsAsync(cancellationToken);
            }
            else if (claims.HasValue)
            {
                foreach (var session in DbContext.Query<UserSession>().Where(x => x.UserId == Id).ToList())
                    session.InvalidateAfterSave();
            }
            if (roles != null) ApplyValidatedRoles(roles);
            if (organizations != null) ApplyValidatedOrgs(organizations);
            if (request.Username.HasValue)
            {
                if (!legacyNullsPreserve)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户名不可通过此入口修改.");
                var username = request.Username.Value;
                if (username != null && username != Username)
                {
                    if (string.IsNullOrWhiteSpace(username))
                        throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户名不能为空.");
                    CheckReservedUsername(username);
                    if (work.Query<User>().InTenant(TenantCode).Any(other => other.Id != Id && other.Username == username))
                        throw new WriteConflictException(WriteConflictReason.DuplicateValue, "用户名已存在.", "username");
                    Username = username;
                }
            }
            history.Record(this, before, "编辑用户");
        }

        public Lazy<IBlobObject?> AvatarFile => LazyQuery(() => AvatarFile);
        public string? AvatarFileId { get; set; }

        public void ChangePassword(string originPassword, string newPassword)
        {
            if (!this.CheckPassword(originPassword))
            {
                throw new BusinessException(GeexExceptionType.OnPurpose, message: "原密码校验失败.");
            }
            this.SetPassword(newPassword);
        }

        public virtual bool CheckPassword(string password)
        {
            var normalizedPassword = password.ToUpperInvariant();
            var passwordHasher = this.ServiceProvider.GetService<IPasswordHasher<IUser>>();
            return passwordHasher!.VerifyHashedPassword(this, Password, normalizedPassword) != PasswordVerificationResult.Failed;
        }

        public List<UserClaim> Claims { get; set; } = new List<UserClaim>();
        public string? Email { get; set; }
        public bool IsEnable
        {
            get;
            set
            {
                if (field != value && DbContext != null)
                    SessionStamp = Guid.NewGuid().ToString("N");
                field = value;
            }
        }
        [HotChocolate.GraphQLIgnore]
        public string? SessionStamp { get; private set; }
        public string? DeactivationDate { get; internal set; }
        public DateTimeOffset? DeactivationAt { get; internal set; }

        [HotChocolate.GraphQLIgnore]
        public void ScheduleDeactivation(string? date, DateTimeOffset now) => ScheduleDeactivation(date, now, IsEnable);

        private void ScheduleDeactivation(string? date, DateTimeOffset now, bool enabled)
        {
            if (date == null)
            {
                DeactivationDate = null;
                DeactivationAt = null;
                return;
            }
            if (!enabled || !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day) || day < DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime)
                || day == DateOnly.MaxValue)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择已激活用户今天或以后的取消激活日期.");
            DeactivationDate = date;
            DeactivationAt = new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8));
        }

        public string? Nickname { get; set; }

        public IQueryable<UserLogin> Logins => LazyQuery(() => Logins);

        public virtual UserLogin UpsertLogin(
            LoginProviderEnum provider,
            string loginProviderId,
            IEnumerable<Claim>? providerClaims = null)
        {
            var unitOfWork = DbContext as IUnitOfWork
                ?? throw new InvalidOperationException("User must be attached to a UnitOfWork.");
            var login = UserLogin.Find(unitOfWork, provider, loginProviderId);
            if (login == null)
            {
                login = new UserLogin(Id, provider, loginProviderId, providerClaims, unitOfWork);
                if (string.IsNullOrEmpty(login.TenantCode) && !string.IsNullOrEmpty(TenantCode))
                {
                    login.TenantCode = TenantCode;
                }

                return login;
            }

            if (login.UserId != Id)
            {
                throw new BusinessException(
                    GeexExceptionType.ValidationFailed,
                    message: "该登录已绑定其他用户.");
            }

            unitOfWork.Attach(login);
            if (providerClaims != null)
            {
                login.UpdateClaims(providerClaims);
            }

            return login;
        }

        public IReadOnlyList<string> OrgCodes { get; private set => field = value.ToImmutableArray(); } = ImmutableArray<string>.Empty;
        IQueryable<IOrg> IUser.Orgs => Orgs;
        public IQueryable<Org> Orgs => LazyQuery(() => Orgs);
        public List<string> Permissions => Uow.GetEnforcer().GetPermissions(Id);
        public string? PhoneNumber { get; set; }

        public IReadOnlyList<string> RoleIds { get; private set => field = value.ToImmutableArray(); } = ImmutableArray<string>.Empty;

        [AutoBatchLoadDependsOn(nameof(Roles))]
        public List<string> RoleNames
        {
            get
            {
                var roleNames = Roles.Select(x => x.Name).ToList();
                return roleNames;
            }
        }

        IQueryable<IRole> IUser.Roles => Roles;
        public IQueryable<Role> Roles => LazyQuery(() => Roles);

        private string HashPassword(IServiceProvider services, string? password) =>
            services.GetRequiredService<IPasswordHasher<IUser>>().HashPassword(this, password?.ToUpperInvariant());

        public virtual IUser SetPassword(string? password)
        {
            Password = HashPassword(ServiceProvider, password);
            SessionStamp = Guid.NewGuid().ToString("N");
            return this;
        }

        public string Username { get; private set; }
        [BsonElement, BsonIgnoreIfNull]
        private string? UsernameScope { get; set; }

        public override async Task<long> DeleteAsync(CancellationToken cancellation = default)
        {
            if (Id == GeexConstants.SuperAdminId && !ServiceProvider.GetRequiredService<ICurrentUser>().IsSuperAdmin)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户不存在或不可访问.");
            var work = this.RequireTracked();
            await RevokeTrackedSessionsAsync(cancellation);
            foreach (var login in work.Query<UserLogin>().InTenant(TenantCode).Where(x => x.UserId == Id).ToList())
                await login.DeleteAsync(cancellation);
            ApplyValidatedRoles([]);
            await work.Request(new AuthorizeRequest
            {
                AuthorizeTargetType = AuthorizeTargetType.User, Target = Id, AllowedPermissions = [],
                PermissionRevision = work.GetEnforcer().ReadUserGrants(Id).Revision
            }, cancellation);
            work.MarkTenantImpactChanged(TenantCode);
            return await base.DeleteAsync(cancellation);
        }

        public async Task InvalidateSessionsCacheAsync(CancellationToken cancellationToken = default)
        {
            var sessions = DbContext.Query<UserSession>().Where(x => x.UserId == Id).ToList();
            foreach (var session in sessions)
            {
                await session.InvalidateCacheAsync(cancellationToken);
            }
        }

        public async Task RevokeSessionsAsync(CancellationToken cancellationToken = default)
        {
            this.RequireTracked();
            await RevokeTrackedSessionsAsync(cancellationToken);
        }

        private async Task RevokeTrackedSessionsAsync(CancellationToken cancellationToken)
        {
            // A sign-in that began before revocation can commit after the session scan.
            SessionStamp = Guid.NewGuid().ToString("N");
            DbContext.TryEnsureTransaction();
            var sessions = DbContext.Query<UserSession>().Where(x => x.UserId == Id).ToList();
            foreach (var session in sessions)
            {
                session.InvalidateAfterSave();
                await session.DeleteAsync(cancellationToken);
            }
        }

        /// <inheritdoc />
        public void SetTenant(string? code)
        {
            if (this.Id == GeexConstants.SuperAdminId)
            {
                return;
            }
            if (string.IsNullOrEmpty(this.TenantCode))
            {
                this.TenantCode = code;
            }
        }
    }
}
