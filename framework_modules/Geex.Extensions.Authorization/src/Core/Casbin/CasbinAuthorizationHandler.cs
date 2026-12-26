using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;

namespace Geex.Extensions.Authorization.Core.Casbin;

public class CasbinAuthorizationHandler(IRbacEnforcer enforcer) : AuthorizationHandler<CasbinRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, CasbinRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true) return;
        var subject = context.User.FindUserId();
        if (string.IsNullOrEmpty(subject))
        {
            var clientId = context.User.FindClientId();
            if (string.IsNullOrEmpty(clientId)) return;
            subject = "client::" + clientId;
        }

        if (await enforcer.EnforceAsync(subject, requirement.Mod, requirement.Obj, requirement.Field))
            context.Succeed(requirement);
        else
            context.Fail();
    }
}
