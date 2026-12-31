using System.Collections.Generic;
using Geex.Extensions.Authentication;
using Geex.Gql.Types;

namespace Geex.Extensions.Authorization.Gql;

public sealed class AuthorizationQuery(ICurrentUser currentUser, IRbacEnforcer enforcer) : QueryExtension<AuthorizationQuery>
{
    public List<string> MyPermissions() => enforcer.GetPermissions(currentUser.UserId);
}
