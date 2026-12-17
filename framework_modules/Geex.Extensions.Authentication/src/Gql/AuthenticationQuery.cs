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
        descriptor.Field(x => x.SmsPasswordRecoveryAvailable(default));
        descriptor.Field(x => x.MySessions()).Authorize();
    }

    public Task<bool> SmsPasswordRecoveryAvailable(CancellationToken cancellationToken)
        => PasswordRecovery.IsAvailableAsync(uow, cancellationToken);

    public IReadOnlyList<AccountSession> MySessions()
        => AccountSession.ForCurrentUser(uow).Select(x => x.View).ToList();
}
