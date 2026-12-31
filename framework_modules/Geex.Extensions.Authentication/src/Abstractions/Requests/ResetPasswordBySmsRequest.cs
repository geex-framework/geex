using Geex.Gql.Types.Scalars;
using HotChocolate;
using HotChocolate.Types;
using MediatX;

namespace Geex.Extensions.Authentication.Requests;

public record ResetPasswordBySmsRequest : IRequest<bool>
{
    [GraphQLType(typeof(NonNullType<ChinesePhoneNumberType>))]
    public required string PhoneNumber { get; init; }
    public required string Password { get; init; }
    public required string CaptchaKey { get; init; }
    public required string CaptchaCode { get; init; }
}
