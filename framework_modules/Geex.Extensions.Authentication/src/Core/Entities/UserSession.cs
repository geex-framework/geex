using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

using Geex.Extensions.Authentication.Core.Utils;
using Geex.Gql.Attributes;
using Geex.MultiTenant;

using Geex.Storage;

using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

using StackExchange.Redis.Extensions.Core;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Extensions.Authentication.Core.Entities;

public partial class UserSession : Entity<UserSession>
{
    [JsonConstructor]
    protected UserSession()
    {
        ConfigLazyQuery(x => x.User, user => user.Id == UserId, sessions => user => sessions.SelectList(x => x.UserId).Contains(user.Id));
    }

    public Lazy<IAuthUser> User => LazyQuery(() => User);

    public UserSession(string userId, LoginProviderEnum provider, string token, IUnitOfWork? uow = null) : this()
    {
        UserId = userId;
        LoginProvider = provider;
        Token = token;
        LastUpdatedOn = DateTimeOffset.UtcNow;
        uow?.Attach(this);
    }

    [JsonInclude]
    public string UserId { get; private set; } = string.Empty;
    [JsonInclude]
    public LoginProviderEnum LoginProvider { get; private set; }
    [JsonInclude]
    public string Token { get; private set; } = string.Empty;
    [JsonInclude]
    public DateTimeOffset LastUpdatedOn { get; private set; }
    [JsonInclude]
    public List<SupplementaryClaim> SupplementaryClaims { get; private set; } = [];
    [JsonInclude, global::MongoDB.Bson.Serialization.Attributes.BsonIgnore, HotChocolate.GraphQLIgnore]
    public DateTimeOffset ClaimsUserModifiedOn { get; private set; }
    [JsonIgnore]
    [AutoBatchLoadDependsOn(nameof(User))]
    public string Name => User.Value?.Username ?? string.Empty;

    [HotChocolate.GraphQLIgnore, JsonIgnore]
    public string? UserStamp { get; private set; }
    [HotChocolate.GraphQLIgnore, JsonIgnore]
    public string? TenantStamp { get; private set; }

    internal static string TokenBinding(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    internal static async Task<UserSession> StartAsync(
        IAuthUser user, LoginProviderEnum provider, string token, CancellationToken cancellationToken)
    {
        var db = user.DbContext;
        var uow = (IUnitOfWork)db;
        if (!user.IsEnable)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户未激活无法登陆, 如有疑问, 请联系管理员.");

        var tenant = ReadTenant(uow, user.TenantCode);
        if (tenant is { IsEnabled: false })
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "租户已停用, 请联系管理员.");

        foreach (var guard in uow.ServiceProvider.GetServices<IUserSessionGuard>())
            await guard.BeforeStartAsync(user, provider, cancellationToken);

        // The first write serializes sign-ins, including creation of the local login.
        // Only a transaction started here can be restarted without losing caller writes.
        var ownsTransaction = db.SupportTransaction && !db.Session.IsInTransaction;
        var collection = db.Collection<UserSession>();
        for (var attempt = 0; ; ++attempt)
        {
            if (ownsTransaction) db.Session.StartTransaction();
            var now = DateTimeOffset.UtcNow;
            var update = Builders<UserSession>.Update
                .SetOnInsert(BsonSerializer.LookupDiscriminatorConvention(typeof(UserSession)).ElementName,
                    BsonClassMap.LookupClassMap(typeof(UserSession)).Discriminator)
                .SetOnInsert(x => x.CreatedOn, now)
                .Set(x => x.ModifiedOn, now)
                .Set(x => x.LastUpdatedOn, now)
                .Set(x => x.Token, token)
                .Set(x => x.UserStamp, user.SessionStamp)
                .Set(x => x.TenantStamp, tenant?.SessionStamp)
                .Set(x => x.SupplementaryClaims, []);
            UserSession session;
            try
            {
                session = await collection.FindOneAndUpdateAsync(db.Session,
                    Builders<UserSession>.Filter.Where(x => x.UserId == user.Id && x.LoginProvider == provider), update,
                    new FindOneAndUpdateOptions<UserSession> { IsUpsert = true, ReturnDocument = ReturnDocument.After },
                    cancellationToken);
            }
            catch (MongoException error) when (ownsTransaction && attempt < 12 &&
                (error.HasErrorLabel("TransientTransactionError") || error is MongoCommandException { Code: 11000 }))
            {
                if (db.Session.IsInTransaction) await db.Session.AbortTransactionAsync(CancellationToken.None);
                await Task.Delay(Random.Shared.Next(5, Math.Min(200, 15 << attempt)), cancellationToken);
                continue;
            }

            db.Detach(typeof(UserSession), session.Id);
            uow.AttachNoTracking(session);
            session.InvalidateAfterSave();
            return session;
        }
    }

    private static ITenant? ReadTenant(IUnitOfWork uow, string? code)
    {
        if (string.IsNullOrEmpty(code) || uow.ServiceProvider.GetService<ICurrentTenant>() == null) return null;
        return uow.Query<ITenant>().FirstOrDefault(x => x.Code == code);
    }

    // 派生的授权码/Cookie 和访问令牌可能有更长的期限. 它们共同受原始会话的签发期限约束.
    internal JwtSecurityToken? ReadActiveToken(GeexJwtSecurityTokenHandler handler)
    {
        if (!handler.CanReadToken(Token)) return null;
        var token = handler.ReadJwtToken(Token);
        return token.ValidTo > DateTime.UtcNow ? token : null;
    }

    internal static async Task<bool> IsActiveAsync(
        IUnitOfWork uow, string userId, LoginProviderEnum provider, string binding, CancellationToken cancellationToken)
    {
        var session = await uow.DbContext.Collection<UserSession>().WithReadPreference(ReadPreference.Primary)
            .Find(x => x.UserId == userId && x.LoginProvider == provider).FirstOrDefaultAsync(cancellationToken);
        if (session == null || TokenBinding(session.Token) != binding ||
            session.ReadActiveToken(uow.ServiceProvider.GetRequiredService<GeexJwtSecurityTokenHandler>()) == null)
            return false;

        using var filters = uow.DbContext.DisableAllDataFilters();
        var user = uow.Query<IAuthUser>().GetById(userId);
        if (user == null || !user.IsEnable || user.SessionStamp != session.UserStamp) return false;
        var tenant = ReadTenant(uow, user.TenantCode);
        return tenant is not { IsEnabled: false } && tenant?.SessionStamp == session.TenantStamp;
    }

    internal async Task<bool> RevokeAsync(CancellationToken cancellationToken = default)
    {
        if (DbContext.SupportTransaction && !DbContext.Session.IsInTransaction)
            DbContext.Session.StartTransaction();
        var deleted = await DbContext.Collection<UserSession>().DeleteOneAsync(DbContext.Session,
            x => x.Id == Id && x.Token == Token, cancellationToken: cancellationToken);
        if (deleted.DeletedCount == 0) return false;
        InvalidateAfterSave();
        DbContext.Detach(this);
        return true;
    }

    [HotChocolate.GraphQLIgnore]
    public void InvalidateAfterSave()
    {
        var redis = Uow.ServiceProvider.GetRequiredService<IRedisDatabase>();
        var key = CacheKey;
        DbContext.AfterSave(key, () => redis.RemoveNamedAsync<UserSession>(key));
    }

    public async Task<bool> InvalidateCacheAsync(CancellationToken cancellationToken = default)
    {
        var redis = Uow.ServiceProvider.GetRequiredService<IRedisDatabase>();
        return await redis.RemoveNamedAsync<UserSession>(CacheKey);
    }

    public async Task RefreshCacheAsync(
        IEnumerable<SupplementaryClaim> claims,
        TimeSpan? expireIn = null,
        CancellationToken cancellationToken = default)
    {
        // Refreshing the cache must not dirty the session shared by concurrent business requests.
        var cachedSession = (UserSession)MemberwiseClone();
        cachedSession.SupplementaryClaims = claims.ToList();
        cachedSession.ClaimsUserModifiedOn = User.Value.ModifiedOn;
        var redis = Uow.ServiceProvider.GetRequiredService<IRedisDatabase>();
        await redis.SetNamedAsync(
            cachedSession,
            keyOverride: CacheKey,
            expireIn: expireIn,
            token: cancellationToken);
    }

    public string CacheKey => GetCacheKey(UserId, LoginProvider);

    public static string GetCacheKey(string userId, LoginProviderEnum provider)
        => $"{userId}:{provider}";
}
