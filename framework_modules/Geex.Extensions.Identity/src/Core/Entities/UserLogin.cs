using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.MultiTenant;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.Identity.Core.Entities
{
    public partial class UserLogin : Entity<UserLogin>, ITenantFilteredEntity, IRevisioned
    {
        protected UserLogin()
        {
        }

        public UserLogin(
            string userId,
            LoginProviderEnum loginProvider,
            string loginProviderId,
            IEnumerable<Claim>? providerClaims = null,
            IUnitOfWork? uow = null)
        {
            UserId = userId;
            LoginProvider = loginProvider;
            LoginProviderId = loginProviderId;
            LoginProviderClaims = providerClaims?.Select(x => new UserClaim(x.Type, x.Value)).ToList() ?? [];
            uow?.Attach(this);
        }

        [HotChocolate.GraphQLIgnore]
        public string Revision { get; set => field = value ?? ""; } = "";
        public string UserId { get; private set; } = string.Empty;
        public LoginProviderEnum LoginProvider { get; private set; }
        public string LoginProviderId { get; private set; } = string.Empty;
        public List<UserClaim> LoginProviderClaims { get; private set; } = [];
        public string? TenantCode { get; set; }

        public void UpdateClaims(IEnumerable<Claim> providerClaims)
        {
            LoginProviderClaims = providerClaims.Select(x => new UserClaim(x.Type, x.Value)).ToList();
        }

        internal static async Task EnsureLocalAsync(IUnitOfWork uow, User user, CancellationToken cancellationToken)
        {
            var now = DateTimeOffset.UtcNow;
            var login = await uow.DbContext.Collection<UserLogin>().FindOneAndUpdateAsync(uow.DbContext.Session,
                Builders<UserLogin>.Filter.Where(TenantScope.For<UserLogin>(user.TenantCode))
                    & Builders<UserLogin>.Filter.Where(x => x.LoginProvider == LoginProviderEnum.Local && x.LoginProviderId == user.Id),
                Builders<UserLogin>.Update
                    .SetOnInsert(BsonSerializer.LookupDiscriminatorConvention(typeof(UserLogin)).ElementName,
                        BsonClassMap.LookupClassMap(typeof(UserLogin)).Discriminator)
                    .SetOnInsert(x => x.CreatedOn, now)
                    .SetOnInsert(x => x.ModifiedOn, now)
                    .SetOnInsert(x => x.TenantCode, user.TenantCode)
                    .SetOnInsert(x => x.UserId, user.Id)
                    .SetOnInsert(x => x.LoginProviderClaims, []),
                new FindOneAndUpdateOptions<UserLogin> { IsUpsert = true, ReturnDocument = ReturnDocument.After },
                cancellationToken);
            if (login.UserId != user.Id)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "该登录已绑定其他用户.");
        }

        public static UserLogin? Find(
            IUnitOfWork uow,
            LoginProviderEnum provider,
            string loginProviderId)
        {
            var tenant = uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            return uow.Query<UserLogin>().InTenant(tenant)
                .FirstOrDefault(x => x.LoginProvider == provider && x.LoginProviderId == loginProviderId);
        }

        public static User? FindUser(
            IUnitOfWork uow,
            LoginProviderEnum provider,
            string loginProviderId)
        {
            return Find(uow, provider, loginProviderId)?.LinkedUser(uow);
        }

        internal User? LinkedUser(IUnitOfWork uow) =>
            uow.Query<User>().InTenant(TenantCode).FirstOrDefault(x => x.Id == UserId);
    }
}
