using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Utils;
using Geex.Extensions.Authorization;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.Identity.Core;
using Geex.Extensions.Identity.Core.Handlers;
using Geex.Extensions.Identity.Gql;
using Geex.Extensions.Identity.Utils;
using Geex.Extensions.Messaging;
using Geex.Extensions.Settings;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MongoDB.Entities.Interceptors;
using Volo.Abp.Modularity;
using System;
using System.Linq;
using Geex.MultiTenant;
using Geex.Extensions.BackgroundJob;

namespace Geex.Extensions.Identity
{
    [DependsOn(typeof(AuthenticationModule), typeof(AuthorizationModule), typeof(BlobStorageModule), typeof(SettingsModule), typeof(MessagingModule), typeof(BackgroundJobModule))]
    public class IdentityModule : GeexModule<IdentityModule>
    {
        /// <inheritdoc />
        public override void PostConfigureServices(ServiceConfigurationContext context)
        {
            base.PostConfigureServices(context);
            foreach (var type in KnownModuleAssembly.SelectMany(assembly => assembly.DefinedTypes))
            {
                if (type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters &&
                    typeof(IOrgFilteredEntity).IsAssignableFrom(type))
                    RegisterOrgReferenceHandler(context.Services, type);
            }
        }

        private static void RegisterOrgReferenceHandler(IServiceCollection services, Type entityType)
        {
            var handler = typeof(ITenantFilteredEntity).IsAssignableFrom(entityType)
                ? typeof(OrgCodeReferenceHandler<>)
                : typeof(UnscopedOrgReferenceHandler<>);
            services.TryAddEnumerable(ServiceDescriptor.Transient(
                typeof(MediatR.INotificationHandler<OrgCodeChangedEvent>), handler.MakeGenericType(entityType)));
        }

        public override void ConfigureServices(ServiceConfigurationContext context)
        {
            context.Services.AddScoped<IDataFilter<IOrgFilteredEntity>, OrgDataFilter>();
            context.Services.AddTransient<IPasswordHasher<IUser>, PasswordHasher<IUser>>();
            context.Services.AddTransient<IUserCreationValidator, UserCreationValidator>();
            SchemaBuilder.AddErrorFilter<IdentityKeyErrorFilter>();
            context.Services.AddTransient<UserHandler>();
            context.Services.TryAddSingleton(TimeProvider.System);
            context.Services.AddScoped<UserChangeHistory>();
            context.Services.AddScoped<UserDeactivationService>();
            context.Services.AddJob<UserDeactivationJob>("* * * * *");
            context.Services.AddTransient<OrgHandler>();
            context.Services.AddTransient<RoleHandler>();
            context.Services.TryAddEnumerable(new ServiceDescriptor(typeof(ISubClaimsTransformation), typeof(IdentitySubClaimsTransformation), ServiceLifetime.Singleton));
            base.ConfigureServices(context);
        }
    }
}
