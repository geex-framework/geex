using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Geex.Storage;

using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Identity.Core.Entities
{
    public partial class User : Entity<User>, IUser, IAuthUser
    {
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
        }

        public User(ICreateUserRequest request, IUnitOfWork? uow = default) : this()
        {
            CheckReservedUsername(request.Username);
            Initialize(request, uow!);
        }

        internal static void InitializeHostAdministrator(CreateUserRequest request, IUnitOfWork uow)
        {
            var admin = new User();
            admin.Initialize(request with { Username = GeexConstants.SuperAdminName }, uow);
            // Attach 依据空 ID 识别新实体, 完成跟踪后才能分配固定 ID.
            admin.Id = GeexConstants.SuperAdminId;
        }

        private void Initialize(ICreateUserRequest request, IUnitOfWork uow)
        {
            ApplyCreation(request, uow.ServiceProvider.GetRequiredService<IUserCreationValidator>());
            Password = HashPassword(uow.ServiceProvider, request.Password);
            uow.Attach(this);
        }

        internal static void CheckReservedUsername(string username)
        {
            if (username is GeexConstants.SuperAdminId or GeexConstants.SuperAdminName)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户名不能使用宿主管理员的保留登录标识.");
        }

        internal static void ValidateCreation(ICreateUserRequest request, IUserCreationValidator validator)
        {
            CheckReservedUsername(request.Username);
            new User().ApplyCreation(request, validator);
        }

        private void ApplyCreation(ICreateUserRequest request, IUserCreationValidator validator)
        {
            this.Username = request.Username;
            this.Email = request.Email;
            this.PhoneNumber = request.PhoneNumber;
            this.Nickname = request.Nickname;
            this.AvatarFileId = request.AvatarFileId;
            this.IsEnable = request.IsEnable;
            validator.Check(this);
        }
        /// <summary>
        /// 注意：此处的 Password 是经过二次哈希处理的密码，前端会单独将密码进行哈希处理后传入, 数据库存储值为二次加盐哈希后的值。
        /// </summary>
        public string Password { get; internal set; }
        public string? TenantCode { get; set; }

        public virtual async Task AddOrg(IOrg entity)
        {
            this.OrgCodes.AddIfNotContains(entity.Code);
            this.AddDomainEvent(new UserOrgChangedEvent(this.Id, this.OrgCodes.ToList()));
        }

        public virtual async Task AssignOrgs(IEnumerable<IOrg> orgs)
        {
            this.OrgCodes = orgs.Select(x => x.Code).ToList();
            this.AddDomainEvent(new UserOrgChangedEvent(this.Id, orgs.Select(x => x.Code).ToList()));
        }

        public virtual async Task AssignOrgs(IEnumerable<string> orgs)
        {
            this.OrgCodes = orgs.ToList();
            this.AddDomainEvent(new UserOrgChangedEvent(this.Id, orgs.ToList()));
        }

        public virtual async Task AssignRoles(IEnumerable<IRole> roles)
        {
            await this.AssignRoles(roles.Select(x => x.Id).ToList());
        }

        public virtual async Task AssignRoles(IEnumerable<string> roles)
        {
            this.RoleIds = roles.ToList();
            var unitOfWork = this.ServiceProvider.GetService<IUnitOfWork>();
            var request = new UserRoleChangeRequest(this.Id, roles.ToList());
            await unitOfWork.Request(request);
        }

        public virtual Task AssignRoles(params string[] roles)
        {
            return this.AssignRoles(roles.ToList());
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
        public void ScheduleDeactivation(string? date, DateTimeOffset now)
        {
            if (date == null)
            {
                DeactivationDate = null;
                DeactivationAt = null;
                return;
            }
            if (!IsEnable || !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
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

        public List<string> OrgCodes { get; set; } = new List<string>();
        IQueryable<IOrg> IUser.Orgs => Orgs;
        public IQueryable<Org> Orgs => LazyQuery(() => Orgs);
        public List<string> Permissions => DbContext.ServiceProvider.GetService<IUnitOfWork>().Request(new GetSubjectPermissionsRequest(this.Id)).Result.ToList();
        public string? PhoneNumber { get; set; }

        public List<string> RoleIds { get; internal set; } = new List<string>();

        public List<string> RoleNames
        {
            get
            {
                var roleNames = Roles.Select(x => x.Name).ToList();
                return roleNames;
            }
        }

        public IQueryable<IRole> Roles => DbContext.Query<Role>().InTenant(TenantCode).Where(x => RoleIds.Contains(x.Id));

        private string HashPassword(IServiceProvider services, string? password) =>
            services.GetRequiredService<IPasswordHasher<IUser>>().HashPassword(this, password?.ToUpperInvariant());

        public virtual IUser SetPassword(string? password)
        {
            Password = HashPassword(ServiceProvider, password);
            SessionStamp = Guid.NewGuid().ToString("N");
            return this;
        }

        public string Username { get; set; }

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
            // A sign-in that began before revocation can commit after the session scan.
            SessionStamp = Guid.NewGuid().ToString("N");
            if (DbContext.SupportTransaction && !DbContext.Session.IsInTransaction)
                DbContext.Session.StartTransaction();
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
