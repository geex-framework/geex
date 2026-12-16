using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authentication.Requests;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Authentication.Gql
{
    public sealed class AuthenticationMutation : MutationExtension<AuthenticationMutation>
    {
        protected override void Configure(IObjectTypeDescriptor<AuthenticationMutation> descriptor)
        {
            base.Configure(descriptor);
            descriptor.Field(x => x.Authenticate(default));
            descriptor.Field(x => x.ResetPasswordBySms(default!));
            descriptor.Field(x => x.RevokeMySession(default!)).Authorize();
            descriptor.Field(x => x.UnlinkLogin(default!)).Authorize();
            descriptor.Field(x => x.FederateAuthenticate(default));
            descriptor.Field(x => x.ResolveLogin(default));
            descriptor.Field(x => x.LinkLogin(default)).Authorize();
            descriptor.Field(x => x.RegisterAndLinkLogin(default));
            descriptor.Field(x => x.CancelAuthentication());
            descriptor.Field(x => x.GeneratePersonalAccessToken(default)).Authorize();
        }

        private readonly IUnitOfWork _uow;

        public AuthenticationMutation(IUnitOfWork uow)
        {
            this._uow = uow;
        }

        public async Task<UserSession> Authenticate(AuthenticateRequest request) => await _uow.Request(request);

        public async Task<UserSession> FederateAuthenticate(FederateAuthenticateRequest request) => await _uow.Request(request);

        public async Task<ResolveLoginResult> ResolveLogin(ResolveLoginRequest request) =>
            await _uow.Request(request);

        public async Task<UserSession> LinkLogin(LinkLoginRequest request) =>
            await _uow.Request(request);

        public async Task<UserSession> RegisterAndLinkLogin(RegisterAndLinkLoginRequest request) =>
            await _uow.Request(request);

        public Task<bool> ResetPasswordBySms(ResetPasswordBySmsRequest request) => _uow.Request(request);

        public Task<bool> UnlinkLogin(UnlinkLoginRequest request) => _uow.Request(request);

        public async Task<bool> RevokeMySession(string id)
        {
            var (session, _) = AccountSession.ForCurrentUser(_uow).FirstOrDefault(x => x.View.Id == id);
            return session != null && await session.RevokeAsync();
        }

        public async Task<bool> CancelAuthentication()
        {
            var session = _uow.GetCurrentUser()?.Session;
            return session != null && await session.RevokeAsync();
        }

        public async Task<UserSession> GeneratePersonalAccessToken(GeneratePersonalAccessTokenRequest request) =>
            await _uow.Request(request);
    }
}
