using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Geex.Extensions.Authorization.Core.Casbin;

public class CasbinAuthorizationPolicyProvider(IOptions<AuthorizationOptions> options)
    : DefaultAuthorizationPolicyProvider(options)
{
    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (string.IsNullOrEmpty(policyName)) return await GetDefaultPolicyAsync();

        var registered = await base.GetPolicyAsync(policyName);
        return registered ?? new AuthorizationPolicyBuilder(await GetDefaultPolicyAsync())
            .AddRequirements(new CasbinRequirement(policyName))
            .Build();
    }
}
