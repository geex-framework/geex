using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Utils;
using Geex.Extensions.Authorization;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.Identity.Core;
using Geex.Extensions.Identity.Core.Handlers;
using Geex.Extensions.Identity.Core.Entities;
using MongoDB.Driver;
using MongoDB.Entities;
using Volo.Abp;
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
        protected override string ClientModuleName => ModuleDisplayName;

        /// <inheritdoc />
        public override void PostConfigureServices(ServiceConfigurationContext context)
        {
            base.PostConfigureServices(context);
            foreach (var type in KnownModuleAssembly.SelectMany(assembly => assembly.DefinedTypes))
            {
                if (type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters &&
                    typeof(IOrgFilteredEntity).IsAssignableFrom(type))
                    RegisterOrgReference(context.Services, type);
            }
        }

        private static void RegisterOrgReference(IServiceCollection services, Type entityType)
        {
            var reference = typeof(ITenantFilteredEntity).IsAssignableFrom(entityType)
                ? typeof(TenantOrgReference<>)
                : typeof(UnscopedOrgReference<>);
            services.TryAddEnumerable(ServiceDescriptor.Transient(
                typeof(IOrgReference), reference.MakeGenericType(entityType)));
        }

        public override void OnPreApplicationInitialization(ApplicationInitializationContext context)
        {
            base.OnPreApplicationInitialization(context);
            // 唯一索引将缺失和 null 归为同一键, 与宿主实际使用的空串不同.
            if (DB.Collection<Role>().Find(Builders<Role>.Filter.Eq(x => x.TenantCode, null)).Any())
                throw new InvalidOperationException("角色存在缺失或为 null 的 TenantCode. 请先核对同租户重码并将宿主角色的 TenantCode 统一为空串.");
            if (DB.Collection<User>().Find(Builders<User>.Filter.Eq(x => x.TenantCode, null)).Any())
                throw new InvalidOperationException("用户存在缺失或为 null 的 TenantCode. 请先核对同租户重复联系方式并将宿主用户的 TenantCode 统一为空串.");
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
            context.Services.TryAddEnumerable(ServiceDescriptor.Scoped<ISubClaimsTransformation, IdentitySubClaimsTransformation>());
            base.ConfigureServices(context);
        }
    }
}
