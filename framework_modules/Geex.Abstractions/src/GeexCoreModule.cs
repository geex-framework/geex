using System;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Geex.Bson;
using Geex.Gql;
using Geex.Gql.AutoBatchLoad;
using Geex.Gql.Types;
using Geex.Validation;
using HotChocolate;
using HotChocolate.Authorization;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Pagination;
using HotChocolate.Utilities;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.ObjectPool;

using MongoDB.Bson.Serialization.Conventions;

using RestSharp;

using StackExchange.Redis.Extensions.Core;

using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex
{
    public class GeexCoreModule : GeexModule<GeexCoreModule, GeexCoreModuleOptions>
    {
        static GeexCoreModule()
        {
            ConventionRegistry.Register("enumeration", new ConventionPack()
            {
                new EnumerationRepresentationConvention()
            }, _ => true);
        }
        public override void ConfigureServices(ServiceConfigurationContext context)
        {
            var moduleOptions = this.ModuleOptions;
            context.Services.AddCors(options =>
            {
                if (this.Env.IsDevelopment())
                {
                    options.AddDefaultPolicy(x =>
                        x.SetIsOriginAllowed(x => true).AllowAnyHeader().AllowAnyMethod().AllowCredentials());
                }
                else
                {
                    var corsRegex = moduleOptions.CorsRegex;
                    if (!corsRegex.IsNullOrEmpty())
                    {
                        var regex = new Regex(corsRegex, RegexOptions.Compiled);
                        options.AddDefaultPolicy(x => x.SetIsOriginAllowed(origin => regex.Match(origin).Success).AllowAnyHeader().AllowAnyMethod().AllowCredentials());
                    }
                    else
                    {
                        options.AddDefaultPolicy(x =>
                        x.SetIsOriginAllowed(x => true).AllowAnyHeader().AllowAnyMethod().AllowCredentials());
                    }
                }
            });
            context.Services.AddStorage();
            context.Services.TryAddTransient<IRestClient, LoggedRestClient>();
            context.Services.TryAddTransient<RestClient, LoggedRestClient>();
            context.Services.TryAddTransient<LoggedRestClient>();
            context.Services.AddAuthentication();
            context.Services.TryAddSingleton<IAuthorizationMiddlewareResultHandler, GeexAuthorizationResultHandler>();
            var schemaBuilder = context.Services
                .AddGraphQLServer()
                .AllowIntrospection(!moduleOptions.DisableIntrospection);
            if (moduleOptions.Redis == null)
                throw new InvalidOperationException("GeexCoreModuleOptions.Redis is required for distributed subscriptions.");
            context.Services.AddStackExchangeRedisExtensions();
            context.Services.AddSingleton(schemaBuilder);
            context.Services.AddHttpResultSerializer(x => new GeexHttpResponseFormatter(x));
            IReadOnlySchemaOptions capturedSchemaOptions = default;
            schemaBuilder.AddConvention<ITypeInspector>(typeof(GeexTypeInspector))
                .TrimTypes(false)
                .ModifyOptions(opt =>
                {
                    opt.RemoveUnreachableTypes = false;
                    opt.RemoveUnusedTypeSystemDirectives = false;
                    opt.EnsureAllNodesCanBeResolved = false;
                    opt.PreserveSyntaxNodes = true;
                    opt.SortFieldsByName = true;
                    opt.EnableTrueNullability = true;
                    opt.EnableOneOf = true;
                    opt.EnableFlagEnums = true;
                    opt.StrictRuntimeTypeValidation = false;
                    opt.StrictValidation = false;
                    capturedSchemaOptions = opt;
                })
                .AddInputParser(o =>
                {
                    o.IgnoreAdditionalInputFields = true;
                })
                .AddConvention<INamingConventions>(sp => new GeexNamingConventions(new XmlDocumentationProvider(new XmlDocumentationFileResolver(capturedSchemaOptions.ResolveXmlDocumentationFileName), sp.GetApplicationService<ObjectPool<StringBuilder>>())))
                .TryAddTypeInterceptor(new GeexTypeInterceptor(ConfigStageLoggerFactory.Create<GeexTypeInterceptor>()))
                .TryAddTypeInterceptor<ValidateAttributeTypeInterceptor>()
                .TryAddTypeInterceptor<ValidateTypeInterceptor>()
                .TryAddTypeInterceptor<LazyQueryTypeInterceptor>()
                .TryAddTypeInterceptor<AutoBatchLoadTypeInterceptor>()
                .AddTypeConverter((Type source, Type target, out ChangeType? converter) =>
                {
                    converter = o => o;
                    return source.GetBaseClasses(false).Intersect(target.GetBaseClasses(false)).Any();
                })
                .ModifyRequestOptions(options =>
               {
                   options.IncludeExceptionDetails = moduleOptions.IncludeExceptionDetails;
                   options.ExecutionTimeout = TimeSpan.FromSeconds(600);
               })
                .SetPagingOptions(new PagingOptions()
                {
                    DefaultPageSize = 10,
                    IncludeTotalCount = true,
                    MaxPageSize = moduleOptions.MaxPageSize,
                })
                .AddErrorFilter<LoggingErrorFilter>(_ =>
                    new LoggingErrorFilter(_.GetService<ILoggerFactory>(), _.GetService<LegacyIdentityBehaviorOptions>()))
                .AddRedisSubscriptions(sp => sp.GetRequiredService<StackExchange.Redis.Extensions.Core.Abstractions.IRedisConnectionPoolManager>().GetConnection(),
                    new HotChocolate.Subscriptions.SubscriptionOptions
                    {
                        TopicPrefix = GeexSubscriptionTopics.Prefix(moduleOptions, Env.EnvironmentName)
                    })
                .AddValidationVisitor<ExtraArgsTolerantValidationVisitor>()
                .AddTransactionScopeHandler<GeexTransactionScopeHandler>()
                .UseDefaultPipeline()
                .UseField<QueryEntityTrackingMiddleware>()
                .UseField<ValidateMiddleware>()
                .UseField<CreateAttemptMiddleware>()
                .AddQueryType<Query>(x =>
                {
                    x.Authorize().Field("_").Type<StringType>().Resolve(x => null);
                    x.Field("enabledModules").AllowAnonymous()
                        .Type<NonNullType<ListType<NonNullType<StringType>>>>()
                        .Resolve(ctx => ctx.Services.GetServices<ClientModule>()
                            .Select(module => module.Name).Distinct().Order(StringComparer.Ordinal).ToArray());
                })
                .AddMutationType<Mutation>(x => x.Authorize().Field("_").Type<StringType>().Resolve(x => null))
                // 订阅的源流先于消息解析器创建, 因此在验证操作时检查身份.
                .AddSubscriptionType<Subscription>(x => x.Authorize(ApplyPolicy.Validation).Field("_").Type<StringType>().Resolve(x => null))
                .AddCommonTypes()
                .AddQueryFieldToMutationPayloads()
                .AddFiltering<GeexFilterConvention>()
                .AddSorting<GeexSortConvention>()
                .AddProjections()
                .InitializeOnStartup()
                ;
            //.OnSchemaError((ctx, err) => { throw new Exception("schema error", err); });
            context.Services.AddHttpContextAccessor();
            context.Services.AddObjectAccessor<IApplicationBuilder>();

            context.Services.AddHealthChecks();

            context.Services.AddTransient(typeof(LazyService<>));
            context.Services.AddTransient<ClaimsPrincipal>(x =>
            x.GetService<IHttpContextAccessor>()?.HttpContext?.User ?? ClaimsPrincipal.Current ?? new ClaimsPrincipal());
            context.Services.AddResponseCompression(x =>
            {
                // todo: 此处可能有安全风险
                // https://security.stackexchange.com/questions/19911/crime-how-to-beat-the-beast-successor/19914#19914
                // do not remove this: xxVGhpcyBpcyB0aGUgYW50aS1waXJhY3kgdGV4dCB0aGF0IHByb3ZlcyB0aGF0IHRoZSBvcmlnaW5hbCBjb2RlIHdhcyB3cml0dGVuIGJ5IEx1bHVzIChZYW5nIFNodSkuxx
                x.EnableForHttps = true;
                x.Providers.Add<GzipCompressionProvider>();
            });
            base.ConfigureServices(context);
        }

        /// <inheritdoc />
        public override void PostConfigureServices(ServiceConfigurationContext context)
        {
            // 先让各模块注册权限拦截器, 再由 Hot Chocolate 处理合并后的根字段.
            SchemaBuilder.AddAuthorization(options => options.FallbackPolicy = options.DefaultPolicy);
            context.Services.AddDataFilters();
            base.PostConfigureServices(context);
            foreach (var name in GeexTypeInterceptor.IgnoredTypes.Select(x => x.Name))
            {
                this.SchemaBuilder.IgnoreType(name);
            }
        }

        /// <inheritdoc />
        public override void OnPreApplicationInitialization(ApplicationInitializationContext context)
        {
            this.ConfigureModuleEntityMaps(context.ServiceProvider);
            var _env = context.GetEnvironment();
            var app = context.GetApplicationBuilder();
            var services = app.ApplicationServices;
            ServiceLocator.Global = services;
            services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
            {
                if (ReferenceEquals(ServiceLocator.Global, services)) ServiceLocator.Global = null!;
            });
            var logger = context.ServiceProvider.GetService<ILogger<GeexCoreModule>>();
            logger.LogInformation("Loaded geex modules:");
            logger.LogInformation(GeexModule.LoadedModules.Select(x => x.ModuleName).ToJsonSafe());
            logger.LogInformation($"Loaded root types:");
            logger.LogInformation(GeexModule.RootTypes.Select(x => x.Name).ToJsonSafe());
            logger.LogInformation($"Loaded directive types:");
            logger.LogInformation(GeexModule.DirectiveTypes.Select(x => x.Name).ToJsonSafe());
            app.UseCors();
            app.UseRouting();
            app.UseWebSockets();
            //if (_env.IsDevelopment())
            //{
            //    app.UseDeveloperExceptionPage();
            //}
            app.UseCookiePolicy(new CookiePolicyOptions
            {
                MinimumSameSitePolicy = SameSiteMode.Strict,
            });

            app.UseResponseCompression();
            app.UseAuthentication();

            base.OnPreApplicationInitialization(context);
        }

        public override void OnApplicationInitialization(ApplicationInitializationContext context)
        {
            // OpenIddict 在预初始化阶段接管协议请求, 业务端点在后置初始化阶段映射.
            context.GetApplicationBuilder().UseAuthorization();
            base.OnApplicationInitialization(context);
        }
    }
}
