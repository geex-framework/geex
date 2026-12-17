using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Identity.Gql;

public record LinkedLogin(string Id, LoginProviderEnum LoginProvider, string AccountSuffix);

public sealed class LinkedLoginQuery(IUnitOfWork uow) : QueryExtension<LinkedLoginQuery>
{
    protected override void Configure(IObjectTypeDescriptor<LinkedLoginQuery> descriptor)
    {
        base.Configure(descriptor);
        descriptor.Field(x => x.MyLinkedLogins()).Authorize();
    }

    public IReadOnlyList<LinkedLogin> MyLinkedLogins()
    {
        var userId = uow.GetCurrentUser()?.UserId;
        if (string.IsNullOrEmpty(userId)) return [];
        return uow.Query<UserLogin>().Where(x => x.UserId == userId).ToList()
            .Where(x => x.LoginProvider != LoginProviderEnum.Local && x.LoginProvider != LoginProviderEnum.PersonalAccessToken)
            .Select(x => new LinkedLogin(x.Id, x.LoginProvider, x.LoginProviderId.Length > 4 ? x.LoginProviderId[^4..] : ""))
            .ToList();
    }
}
