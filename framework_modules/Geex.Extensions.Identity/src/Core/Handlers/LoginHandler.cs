using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authentication.Core.Utils;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Requests.Accounting;
using Geex.MultiTenant;
using MediatX;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Extensions.Identity.Core.Handlers
{
    public class LoginHandler :
        IRequestHandler<FederateAuthenticateRequest, UserSession>,
        IRequestHandler<ResolveLoginRequest, ResolveLoginResult>,
        IRequestHandler<LinkLoginRequest, UserSession>,
        IRequestHandler<UnlinkLoginRequest, bool>,
        IRequestHandler<RegisterUserRequest, UserSession>,
        IRequestHandler<RegisterAndLinkLoginRequest, UserSession>,
        IRequestHandler<EnsureLocalLoginRequest, bool>
    {
        private static readonly TimeSpan UserLoginLinkTokenLifetime = TimeSpan.FromMinutes(10);

        private readonly IUnitOfWork _uow;
        private readonly GeexJwtSecurityTokenHandler _tokenHandler;
        private readonly UserTokenGenerateOptions _userTokenGenerateOptions;
        private readonly IEnumerable<ILoginProvider> _loginProviders;
        private readonly IRedisDatabase _redis;
        private readonly ICurrentUser _currentUser;

        public LoginHandler(
            IUnitOfWork uow,
            GeexJwtSecurityTokenHandler tokenHandler,
            UserTokenGenerateOptions userTokenGenerateOptions,
            IEnumerable<ILoginProvider> loginProviders,
            IRedisDatabase redis,
            ICurrentUser currentUser)
        {
            _uow = uow;
            _tokenHandler = tokenHandler;
            _userTokenGenerateOptions = userTokenGenerateOptions;
            _loginProviders = loginProviders;
            _redis = redis;
            _currentUser = currentUser;
        }

        public async Task<UserSession> Handle(FederateAuthenticateRequest request, CancellationToken cancellationToken)
        {
            var identity = await ResolveExternalIdentity(request.LoginProvider, request.Code);
            var login = UserLogin.Find(_uow, identity.Provider, identity.LoginProviderId);
            var user = login?.LinkedUser(_uow)
                ?? throw new BusinessException(
                    GeexExceptionType.NotFound,
                    message: "账号尚未关联本地用户, 请使用 resolveLogin.");
            if (request.LoginProvider == LoginProviderEnum.Local &&
                _uow.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true &&
                _currentUser.Session is { } existing && existing.UserId == user.Id)
                return existing;

            return await BeginLinkedSessionAsync(user, login!, cancellationToken);
        }

        public async Task<ResolveLoginResult> Handle(ResolveLoginRequest request, CancellationToken cancellationToken)
        {
            var local = request.ForLink == true ? RequireLocalUser() : null;
            var identity = await ResolveExternalIdentity(request.LoginProvider, request.Code);
            var login = UserLogin.Find(_uow, identity.Provider, identity.LoginProviderId);
            if (login?.LinkedUser(_uow) is { } user)
            {
                if (local != null)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "该登录已关联本地账号.");
                var session = await BeginLinkedSessionAsync(user, login, cancellationToken);
                return new ResolveLoginResult
                {
                    IsLinked = true,
                    Session = session,
                    DisplayName = identity.DisplayName,
                };
            }

            var userLoginLinkToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var payload = new UserLoginLinkTokenPayload
            {
                LocalUserId = local?.Id,
                LoginProvider = identity.Provider.Value,
                LoginProviderId = identity.LoginProviderId,
                DisplayName = identity.DisplayName,
                Claims = identity.Claims
                    .GroupBy(x => x.Type, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Last().Value),
            };
            await _redis.Database.StringSetAsync(LinkTokenKey(userLoginLinkToken), _redis.Serializer.Serialize(payload), UserLoginLinkTokenLifetime);

            return new ResolveLoginResult
            {
                IsLinked = false,
                UserLoginLinkToken = userLoginLinkToken,
                DisplayName = identity.DisplayName,
            };
        }

        public async Task<bool> Handle(EnsureLocalLoginRequest request, CancellationToken cancellationToken)
        {
            var user = _uow.Query<User>().FirstOrDefault(x => x.Id == request.UserId);
            if (user == null)
            {
                return false;
            }

            await UserLogin.EnsureLocalAsync(_uow, user, cancellationToken);
            return true;
        }

        private IUser RequireLocalUser()
        {
            if (_currentUser.ClaimsIdentity is not { IsAuthenticated: true } identity ||
                identity.GetLoginProvider() != LoginProviderEnum.Local || _currentUser.Session == null ||
                _currentUser.User is not IUser user || (user.TenantCode ?? "") != TenantCode)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请先登录本地账号后再关联登录.");
            return user;
        }

        public async Task<UserSession> Handle(LinkLoginRequest request, CancellationToken cancellationToken)
        {
            var user = RequireLocalUser();
            var payload = await ConsumeUserLoginLinkTokenAsync(request.UserLoginLinkToken, user.Id);
            var provider = LoginProviderEnum.FromValue(payload.LoginProvider);
            var claims = payload.Claims.Select(x => new Claim(x.Key, x.Value)).ToList();
            var login = user.UpsertLogin(provider, payload.LoginProviderId, claims);
            return await BeginLinkedSessionAsync(user, login, cancellationToken);
        }

        public async Task<bool> Handle(UnlinkLoginRequest request, CancellationToken cancellationToken)
        {
            if (_currentUser.User is not User user || _currentUser.Session == null ||
                (user.TenantCode ?? "") != TenantCode || string.IsNullOrWhiteSpace(request.Password) ||
                !user.CheckPassword(request.Password))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "本地账号密码不正确.");

            _uow.DbContext.TryEnsureTransaction();
            var login = _uow.Query<UserLogin>().FirstOrDefault(x => x.Id == request.Id && x.UserId == user.Id);
            if (login == null || login.LoginProvider == LoginProviderEnum.Local ||
                login.LoginProvider == LoginProviderEnum.PersonalAccessToken)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "该登录关联不存在或不可解除.");

            await UserLogin.EnsureLocalAsync(_uow, user, cancellationToken);
            var session = user.GetSessionFromDb(login.LoginProvider);
            if (session != null)
            {
                session.InvalidateAfterSave();
                await session.DeleteAsync(cancellationToken);
            }
            await login.DeleteAsync(cancellationToken);
            return true;
        }

        public async Task<UserSession> Handle(RegisterUserRequest request, CancellationToken cancellationToken)
        {
            _uow.ServiceProvider.GetService<ICurrentTenant>().RequireActiveSelection();
            await _uow.RequireCaptchaAsync(CaptchaPurpose.Register, request.PhoneNumber, request.CaptchaKey, request.CaptchaCode, cancellationToken);
            var user = _uow.Create(new CreateUserRequest
            {
                Username = request.Username,
                Password = request.Password,
                PhoneNumber = request.PhoneNumber,
                Email = request.Email,
            });
            user.UpsertLogin(LoginProviderEnum.Local, user.Id);
            return await BeginSessionAsync(user, LoginProviderEnum.Local, cancellationToken);
        }

        public async Task<UserSession> Handle(RegisterAndLinkLoginRequest request, CancellationToken cancellationToken)
        {
            _uow.ServiceProvider.GetService<ICurrentTenant>().RequireActiveSelection();
            if (request.PhoneNumber != null)
            {
                await _uow.RequireCaptchaAsync(CaptchaPurpose.RegisterAndLinkLogin, request.PhoneNumber, request.CaptchaKey, request.CaptchaCode, cancellationToken);
            }
            var payload = await ConsumeUserLoginLinkTokenAsync(request.UserLoginLinkToken);
            var provider = LoginProviderEnum.FromValue(payload.LoginProvider);
            var claims = payload.Claims.Select(x => new Claim(x.Key, x.Value)).ToList();
            var nickname = request.Nickname ?? payload.DisplayName;
            var user = _uow.Create(new CreateUserRequest
            {
                Username = request.Username,
                Password = request.Password,
                PhoneNumber = request.PhoneNumber,
                Email = request.Email,
                Nickname = nickname ?? request.Username,
                IsEnable = true,
                RoleIds = [],
            });
            var login = user.UpsertLogin(provider, payload.LoginProviderId, claims);
            return await BeginLinkedSessionAsync(user, login, cancellationToken);
        }

        private async Task<UserLoginIdentity> ResolveExternalIdentity(LoginProviderEnum loginProvider, string code)
        {
            var loginProviderInstance = _loginProviders.FirstOrDefault(x => x.Provider == loginProvider);
            var legacyLocal = loginProvider == LoginProviderEnum.Local &&
                _uow.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true;
            if (loginProviderInstance == null || (loginProvider == LoginProviderEnum.Local && !legacyLocal) ||
                loginProvider == LoginProviderEnum.PersonalAccessToken)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请使用有效的外部登录提供方.");
            var identity = await loginProviderInstance.ResolveUserLoginIdentity(code);
            if (identity.Provider != loginProvider || string.IsNullOrWhiteSpace(identity.LoginProviderId))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "外部登录身份无效.");
            return identity;
        }

        private string TenantCode => _uow.ServiceProvider.GetService<ICurrentTenant>()?.Code ?? "";
        private string LinkTokenKey(string token) => $"{nameof(UserLoginLinkTokenPayload)}:{TenantCode}:{token}";

        private async Task<UserLoginLinkTokenPayload> ConsumeUserLoginLinkTokenAsync(string userLoginLinkToken, string? localUserId = null)
        {
            if (userLoginLinkToken is { Length: 64 } && userLoginLinkToken.All(Uri.IsHexDigit))
            {
                var payload = await _redis.Database.StringGetDeleteAsync(LinkTokenKey(userLoginLinkToken));
                if (payload.HasValue && _redis.Serializer.Deserialize<UserLoginLinkTokenPayload>((byte[])payload!) is { } value &&
                    (value.LocalUserId == null || value.LocalUserId == localUserId))
                    return value;
            }
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "UserLoginLinkToken 无效或已过期.");
        }

        private async Task<UserSession> BeginLinkedSessionAsync(IAuthUser user, UserLogin login, CancellationToken cancellationToken)
        {
            if (!_uow.DbContext.SupportTransaction)
                throw new InvalidOperationException("关联登录需要数据库事务支持.");
            var session = await BeginSessionAsync(user, login.LoginProvider, cancellationToken);
            // 即使签发前没有同渠道会话, 登录和解绑也必须竞争同一条关联.
            login.MarkRevisionChanged();
            return session;
        }

        private async Task<UserSession> BeginSessionAsync(IAuthUser user, LoginProviderEnum provider, CancellationToken cancellationToken)
        {
            var token = _tokenHandler.CreateEncodedJwt(new GeexSecurityTokenDescriptor(user.Id, provider, _userTokenGenerateOptions));
            return await user.BeginSessionAsync(provider, token, cancellationToken);
        }
    }
}
