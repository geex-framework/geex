using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.Authorization.Core.Casbin;

public static class CasbinExtensions
{
    public static void AddCasbinAuthorization(this IServiceCollection services)
    {
        services.AddSingleton(_ => new CasbinMongoAdapter(() => DB.Collection<CasbinRule>()));
        services.AddSingleton<RbacEnforcer>();
        services.AddSingleton<IRbacEnforcer>(provider => provider.GetRequiredService<RbacEnforcer>());
        services.AddSingleton<IAuthorizationPolicyProvider, CasbinAuthorizationPolicyProvider>();
        services.AddSingleton<IAuthorizationHandler, CasbinAuthorizationHandler>();
    }
}
