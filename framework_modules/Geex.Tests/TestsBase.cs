using Autofac;
using Autofac.Extensions.DependencyInjection;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Utils;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Identity;
using Geex.Storage;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Tests
{
    public class TestsBase(WebApplicationFactory<Program> factory) : IAsyncLifetime
    {
        private WebApplicationFactory<Program> Factory { get; } = factory;

        /// <inheritdoc />
        public virtual async Task InitializeAsync()
        {
            this.RootService = Factory.Services;
            this.Scope = RootService.CreateScope();
            this.ScopedService = Scope.ServiceProvider;
        }

        public IServiceProvider RootService { get; set; }

        public IServiceProvider ScopedService { get; set; }
        public string GqlEndpoint { get; set; } = "/graphql";

        private sealed class ObservedWork(IServiceProvider services, List<(Type, bool)> queries) : GeexDbContext(services)
        {
            public override IQueryable Query(Type entityType, global::MongoDB.Driver.AggregateOptions? options = null)
            {
                queries.Add((entityType, Session.IsInTransaction));
                return base.Query(entityType, options);
            }
        }

        protected ILifetimeScope ObserveQueries(out IReadOnlyList<(Type Entity, bool InTransaction)> queries)
        {
            var observed = new List<(Type, bool)>();
            queries = observed;
            return RootService.GetRequiredService<ILifetimeScope>().BeginLifetimeScope(builder =>
            {
                // Resolve IServiceScopeFactory locally so nested units of work share the observation.
                builder.Populate([]);
                builder.Register(c => new ObservedWork(c.Resolve<IServiceProvider>(), observed))
                    .As<IUnitOfWork>().InstancePerLifetimeScope();
            });
        }

        protected async Task SaveUserPermissions(string userId, params AppPermission[] permissions)
        {
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await work.Request(new AuthorizeRequest
            {
                Target = userId, AuthorizeTargetType = AuthorizeTargetType.User, AllowedPermissions = [.. permissions],
                PermissionRevision = work.GetEnforcer().ReadUserGrants(userId).Revision
            });
            await work.SaveChanges();
        }

        private HttpClient CreateClient(string? userId = null)
        {
            if (!CaptureGraphQlAttribute.Enabled) return Factory.CreateClient();
            var options = Factory.ClientOptions;
            var handlers = new List<DelegatingHandler> { new CaptureGraphQlAttribute.Handler(userId, ScopedService.GetRequiredService<HotChocolate.ISchema>()) };
            if (options.AllowAutoRedirect) handlers.Add(new RedirectHandler(options.MaxAutomaticRedirections));
            if (options.HandleCookies) handlers.Add(new CookieContainerHandler());
            return Factory.CreateDefaultClient(options.BaseAddress, handlers.ToArray());
        }

        public HttpClient SuperAdminClient
        {
            get
            {
                _ = this.ScopedService.GetService<SuperAdminAuthHandler>();
                var token = SuperAdminAuthHandler.AdminTokenStr;
                var client = CreateClient();
                client.DefaultRequestHeaders.Add("Authorization", $"SuperAdmin {token}");
                return client;
            }
        }

        public HttpClient AnonymousClient => CreateClient();
        public HttpClient UserClient(string userIdentifier)
        {
            var tokenHandler = this.ScopedService.GetService<GeexJwtSecurityTokenHandler>();
            var tokenGenerateOptions = this.ScopedService.GetService<UserTokenGenerateOptions>();
            var uow = this.ScopedService.GetService<IUnitOfWork>();
            var user = GeexCommonAbstractionEntitiesIUserExtensions.MatchUserIdentifier(uow.Query<IUser>(), userIdentifier);
            var token = tokenHandler.CreateEncodedJwt(new GeexSecurityTokenDescriptor(user.Id, LoginProviderEnum.Local, tokenGenerateOptions));
            user.BeginSessionAsync(LoginProviderEnum.Local, token).GetAwaiter().GetResult();
            uow.SaveChanges().GetAwaiter().GetResult();
            var client = CreateClient(user.Id);
            client.DefaultRequestHeaders.Add("Authorization", $"Local {token}");
            return client;
        }

        public IServiceScope Scope { get; set; }

        /// <inheritdoc />
        public virtual async Task DisposeAsync()
        {
            this.Scope.Dispose();
        }
    }
}
