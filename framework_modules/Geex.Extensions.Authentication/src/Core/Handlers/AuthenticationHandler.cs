using System.Linq;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using System.Threading.Tasks;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authentication.Core.Utils;
using Geex.MultiTenant;
using Geex.Extensions.Authentication.Requests;
using MediatX;

namespace Geex.Extensions.Authentication.Core.Handlers
{
    public class AuthenticationHandler :
        IRequestHandler<AuthenticateRequest, UserSession>,
        IRequestHandler<ResetPasswordBySmsRequest, bool>
    {
        private readonly IUnitOfWork _uow;
        private readonly GeexJwtSecurityTokenHandler _tokenHandler;
        private readonly UserTokenGenerateOptions _userTokenGenerateOptions;
        private readonly AuthenticationModuleOptions _options;

        public AuthenticationHandler(
            IUnitOfWork uow,
            GeexJwtSecurityTokenHandler tokenHandler,
            UserTokenGenerateOptions userTokenGenerateOptions,
            AuthenticationModuleOptions options)
        {
            _uow = uow;
            _tokenHandler = tokenHandler;
            _userTokenGenerateOptions = userTokenGenerateOptions;
            _options = options;
        }

        public async Task<bool> Handle(ResetPasswordBySmsRequest request, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.Password))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请输入新密码.");

            var user = await PasswordRecovery.FindAccountAsync(_uow, request.PhoneNumber, cancellationToken);
            await _uow.RequireCaptchaAsync(CaptchaPurpose.PasswordReset, PasswordRecovery.Subject(user),
                request.CaptchaKey, request.CaptchaCode, cancellationToken);
            user.SetPassword(request.Password);
            await user.RevokeSessionsAsync(cancellationToken);
            return true;
        }

        public async Task<UserSession> Handle(AuthenticateRequest request, CancellationToken cancellationToken)
        {
            var identifier = request.UserIdentifier?.Trim() ?? string.Empty;
            if (_options.RequirePasswordLoginCaptcha)
            {
                await _uow.RequireCaptchaAsync(CaptchaPurpose.PasswordLogin, identifier, request.CaptchaKey, request.CaptchaCode, cancellationToken);
            }
            var adminLogin = identifier is GeexConstants.SuperAdminName or GeexConstants.SuperAdminId;
            using var loginScope = adminLogin
                ? _uow.ServiceProvider.GetService<ICurrentTenant>()?.Change(string.Empty) : null;
            var users = _uow.Query<IAuthUser>();
            var user = adminLogin
                ? users.FirstOrDefault(x => x.Id == GeexConstants.SuperAdminId)
                : users.MatchUserIdentifier(identifier);
            if (user == default || !user.CheckPassword(request.Password))
            {
                throw new BusinessException(GeexExceptionType.NotFound, message: "用户名或者密码不正确");
            }

            if (!user.IsEnable)
            {
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户未激活无法登陆, 如有疑问, 请联系管理员.");
            }

            var token = _tokenHandler.CreateEncodedJwt(new GeexSecurityTokenDescriptor(user.Id, LoginProviderEnum.Local, _userTokenGenerateOptions));
            var session = await user.BeginSessionAsync(LoginProviderEnum.Local, token, cancellationToken);
            await _uow.Request(new EnsureLocalLoginRequest { UserId = user.Id }, cancellationToken);
            return session;
        }
    }
}
