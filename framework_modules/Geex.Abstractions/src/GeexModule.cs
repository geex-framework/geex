using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Geex.Migrations;
using Geex.Storage;

using HotChocolate.AspNetCore;
using HotChocolate.Execution.Configuration;

using MediatX;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebSockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using MongoDB.Entities;

using Open.Collections;

using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Logging;
using Volo.Abp.Modularity;

namespace Geex
{
  internal sealed record ClientModule(string Name);

  public abstract class GeexModule<TModule, TModuleOptions> : GeexModule<TModule> where TModule : GeexModule where TModuleOptions : GeexModuleOptions, new()
  {
    protected TModuleOptions ModuleOptions { get; private set; } = null!;
    /// <summary>Check this in ABP initialization hooks before mounting module middleware or endpoints.</summary>
    protected bool IsModuleEnabled => typeof(TModule) == typeof(GeexCoreModule) || ModuleOptions.Enabled;
    internal static IInitLoggerFactory? ConfigStageLoggerFactory { get; set; }
    public ILogger<TModule> Logger => ConfigStageLoggerFactory?.Create<TModule>() ?? (NullLogger<TModule>.Instance as ILogger<TModule>);
    public virtual void ConfigureModuleOptions(Action<GeexModuleOptions> optionsAction)
    {
      optionsAction.Invoke(ModuleOptions);
    }
    public override void PreConfigureServices(ServiceConfigurationContext context)
    {
      ConfigStageLoggerFactory ??= context.Services.GetSingletonInstance<IInitLoggerFactory>();
      base.PreConfigureServices(context);
      context.Services.TryAddSingleton(Configuration.GetModuleOptions<TModuleOptions>());
      ModuleOptions = context.Services.GetSingletonInstance<TModuleOptions>();
      if (!IsModuleEnabled)
      {
        // ABP scans assemblies before calling ConfigureServices.
        SkipAutoServiceRegistration = true;
        return;
      }
      context.Services.Add(new ServiceDescriptor(typeof(GeexModule), this));
      context.Services.Add(new ServiceDescriptor(this.GetType(), this));
    }

    public override void ConfigureServices(ServiceConfigurationContext context)
    {
      if (!IsModuleEnabled)
      {
        Logger.LogInformation("Module {Module} is disabled (Enabled=false), skipping service and schema registration.", typeof(TModule).Name);
        return;
      }

      ConfigureModuleServices(context);
      base.ConfigureServices(context);
    }

    /// <summary>Register services for the enabled module before MediatR and GraphQL registration.</summary>
    protected virtual void ConfigureModuleServices(ServiceConfigurationContext context) { }
  }
  public abstract class GeexModule<TModule> : GeexModule where TModule : GeexModule
  {
    /// <summary>
    /// module name in simple display format
    /// XxxModule => xxx
    /// </summary>
    public new static string ModuleDisplayName { get; } = typeof(TModule).Name.RemovePostFix("Module").ToCamelCase();
    /// <summary>Opt in to anonymous module discovery using the Angular registration key.</summary>
    protected virtual string? ClientModuleName => null;
    public IConfiguration Configuration { get; protected set; }
    public IWebHostEnvironment Env { get; protected set; }

    public virtual void ConfigureModuleEntityMaps(IServiceProvider serviceProvider)
    {
      foreach (var entityMapConfig in serviceProvider.GetServices<IBsonConfig>())
      {
        entityMapConfig.Map();
      }
    }

    public override void ConfigureServices(ServiceConfigurationContext context)
    {
      var assembly = typeof(TModule).Assembly;
      context.Services.AddMediatR(x =>
      {
        x.RegisterServicesFromAssembly(assembly);
        x.AutoRegisterRequestProcessors = true;
      });
      this.SchemaBuilder.TryAddGeexAssembly(assembly);
      if (ClientModuleName is { Length: > 0 } name)
      {
        context.Services.AddSingleton(new ClientModule(name));
      }
      GeexModule.LoadedModules.AddIfNotContains(this);
      base.ConfigureServices(context);
    }

    /// <inheritdoc />
    public override void PreConfigureServices(ServiceConfigurationContext context)
    {
      Configuration = context.Services.GetConfiguration();
      Env = context.Services.GetSingletonInstanceOrNull<IWebHostEnvironment>();
      base.PreConfigureServices(context);
    }
  }
  public class GeexModule : AbpModule
  {
    /// <summary>
    /// module name in simple display format
    /// XxxModule => xxx
    /// </summary>
    public virtual string ModuleName => this.GetType().Name;
    public virtual string ModuleDisplayName => this.ModuleName.RemovePostFix("Module").ToCamelCase();
    public IRequestExecutorBuilder SchemaBuilder => this.ServiceConfigurationContext.Services.GetSingletonInstance<IRequestExecutorBuilder>();
    public static ConcurrentHashSet<Assembly> KnownModuleAssembly { get; } = new ConcurrentHashSet<Assembly>();
    public static ConcurrentHashSet<Type> RootTypes { get; } = new ConcurrentHashSet<Type>();
    public static ConcurrentHashSet<GeexModule> LoadedModules { get; } = new ConcurrentHashSet<GeexModule>();
    public static ConcurrentHashSet<Type> ModuleTypes { get; } = new ConcurrentHashSet<Type>();
    public static ConcurrentHashSet<Type> ClassEnumTypes { get; } = new ConcurrentHashSet<Type>();
    public static ConcurrentHashSet<Type> DirectiveTypes { get; } = new ConcurrentHashSet<Type>();
    public static ConcurrentHashSet<Type> ObjectTypes { get; } = new ConcurrentHashSet<Type>();
    public static ConcurrentDictionary<Type, Type[]> DistributedEventHandlerTypes { get; } = new ConcurrentDictionary<Type, Type[]>();
    public static ConcurrentHashSet<Type> RequestHandlerTypes { get; } = new ConcurrentHashSet<Type>();
  }

  public abstract class GeexEntryModule<T> : GeexModule<T> where T : GeexModule
  {
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
      var coreModuleOptions = context.Services.GetSingletonInstanceOrNull<GeexCoreModuleOptions>();
      var options = coreModuleOptions.RabbitMq;
      context.Services.AddMediatX(enableDistributedEvent: options != null);
      context.Services.AddWebSockets(x => { });

      // Include subscribers declared by the entry module when binding the RabbitMQ queues.
      base.ConfigureServices(context);
      if (options != null)
      {
        context.Services.AddMediatXRabbitMQ(x =>
        {
          x.HostName = options.HostName;
          x.Port = options.Port;
          x.Password = options.Password;
          x.Username = options.Username;
          x.VirtualHost = options.VirtualHost;
          x.Durable = true;
          x.AutoDelete = false;
          x.QueueName = coreModuleOptions.AppName;
          x.DeDuplicationEnabled = true;
          // Get-only event properties carry business data and distinguish deliveries during deduplication.
          x.SerializerSettings = JsonExtension.DefaultSerializeSettings;
          x.EventHandlerTypes = DistributedEventHandlerTypes;
        });
      }

      this.SchemaBuilder.EnsureGqlTypes();
    }

    /// <inheritdoc />
    public override void PostConfigureServices(ServiceConfigurationContext context)
    {
      base.PostConfigureServices(context);
    }

    public override void OnPreApplicationInitialization(ApplicationInitializationContext context)
    {
      var app = context.GetApplicationBuilder();
      //var _env = context.GetEnvironment();
      //var _configuration = context.GetConfiguration();
    }

    /// <inheritdoc />
    public override void OnPostApplicationInitialization(ApplicationInitializationContext context)
    {
      var coreModuleOptions = context.ServiceProvider.GetService<GeexCoreModuleOptions>();
      var app = context.GetApplicationBuilder();
      app.UseEndpoints(endpoints =>
      {
        endpoints.MapHealthChecks("/health").AllowAnonymous();
        endpoints.MapGraphQL().WithOptions(new GraphQLServerOptions()
        {
          EnableSchemaRequests = !coreModuleOptions.DisableIntrospection,
          EnforceMultipartRequestsPreflightHeader = false,
          EnableGetRequests = false,
          Tool =
              {
                        Enable = !coreModuleOptions.DisableIntrospection
              },
        }).AllowAnonymous(); // 同一传输入口包含登录和受保护操作, 由根字段逐项鉴权.
      });
      coreModuleOptions.AutoMigration ??= !Env.IsProduction();
      if (coreModuleOptions.AutoMigration.Value)
      {
        var migrations = context.ServiceProvider.GetServices<DbMigration>();
        var appliedMigrations = DB.Find<Migration>().Project(x => x.Number).ExecuteAsync().ConfigureAwait(false).GetAwaiter().GetResult();

        var sortedMigrations = migrations.OrderBy(x => x.Number);

        foreach (var migration in sortedMigrations)
        {
          if (!appliedMigrations.Contains(migration.Number))
          {
            using var scope = context.ServiceProvider.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().As<GeexDbContext>();
            using var _ = dbContext.DisableAllDataFilters();
            dbContext.MigrateAsync(migration).ConfigureAwait(false).GetAwaiter().GetResult();
          }
        }
      }
      base.OnPostApplicationInitialization(context);
    }
  }
}
