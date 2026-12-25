using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Authentication.Gql;

public sealed class AuthenticationQuery(IUnitOfWork uow) : QueryExtension<AuthenticationQuery>
{
    protected override void Configure(IObjectTypeDescriptor<AuthenticationQuery> descriptor)
    {
        base.Configure(descriptor);
        descriptor.Field(x => x.SmsPasswordRecoveryAvailable(default)).AllowAnonymous();
        descriptor.Field(x => x.PasswordLoginCaptchaRequired()).AllowAnonymous();
    }

    public Task<bool> SmsPasswordRecoveryAvailable(CancellationToken cancellationToken)
        => PasswordRecovery.IsAvailableAsync(uow, cancellationToken);

    public Task<bool> PasswordLoginCaptchaRequired()
        => AuthenticationSettings.IsPasswordLoginCaptchaRequiredAsync(uow);

    public IReadOnlyList<AccountSession> MySessions()
        => AccountSession.ForCurrentUser(uow).Select(x => x.View).ToList();
}
