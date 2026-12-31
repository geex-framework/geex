using Geex.Extensions.Authentication.Core.Entities;
using Geex.Gql.Types.Scalars;
using HotChocolate;
using MediatX;

namespace Geex.Extensions.Authentication.Requests
{
    public record RegisterAndLinkLoginRequest : IRequest<UserSession>
    {
        public string UserLoginLinkToken { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        [GraphQLType(typeof(ChinesePhoneNumberType))]
        public string? PhoneNumber { get; set; }
        public string? CaptchaKey { get; set; }
        public string? CaptchaCode { get; set; }
        public string? Email { get; set; }
        public string? Nickname { get; set; }
    }
}
