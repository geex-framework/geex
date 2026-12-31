using Geex.Extensions.Authentication.Core.Entities;
using Geex.Gql.Types.Scalars;
using HotChocolate;
using HotChocolate.Types;
using MediatX;

// ReSharper disable once CheckNamespace
namespace Geex.Extensions.Requests.Accounting
{
    public record RegisterUserRequest : IRequest<UserSession>
    {
        /// <summary>
        /// 注：此处的 Password 应是经过前端哈希处理后的密码
        /// </summary>
        public required string Password { get; set; }
        public required string Username { get; set; }
        [GraphQLType(typeof(NonNullType<ChinesePhoneNumberType>))]
        public required string PhoneNumber { get; set; }
        public required string CaptchaKey { get; set; }
        public required string CaptchaCode { get; set; }
        public string? Email { get; set; }
    }
}
