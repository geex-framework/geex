using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Authorization.Core.Casbin;

public static class CasbinExtensions
{
    public static void AddCasbinAuthorization(this IServiceCollection services)
    {
        services.AddSingleton<CasbinPolicyCache>();
        services.AddSingleton<PolicyInvalidation>();
        services.AddHostedService(provider => provider.GetRequiredService<PolicyInvalidation>());
        services.AddScoped<RbacEnforcer>();
        services.AddScoped<IRbacEnforcer>(provider => provider.GetRequiredService<RbacEnforcer>());
        services.AddSingleton<IAuthorizationPolicyProvider, CasbinAuthorizationPolicyProvider>();
        services.AddScoped<IAuthorizationHandler, CasbinAuthorizationHandler>();
    }
}
