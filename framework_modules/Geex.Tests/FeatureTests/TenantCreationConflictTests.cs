using Autofac;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.MultiTenant.Api;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.Storage;
using HotChocolate;
using HotChocolate.Execution;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class TenantCreationConflictTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private sealed class Contender(IServiceProvider services) : GeexDbContext(services)
    {
        private int _reads;
        public Action? AfterFirstRead { get; set; }

        public override IMongoCollection<T> Collection<T>()
        {
            // 首次查重时对方尚未提交. 用真实事务控制两次主库读取间的提交顺序.
            if (typeof(T) == typeof(Tenant) && AfterFirstRead != null && ++_reads == 2)
                AfterFirstRead();
            return base.Collection<T>();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingTenantCodeIsDuplicateOnlyAfterTheOtherCreatorCommits(bool commit)
    {
        var code = $"pending_{ObjectId.GenerateNewId()}";
        var first = ScopedService.GetRequiredService<IUnitOfWork>();
        await using var owner = first.StartExplicitTransaction();
        first.Create(new CreateTenantRequest { Code = code, Name = "First" });
        await first.SaveChanges();

        using var scope = RootService.GetRequiredService<ILifetimeScope>().BeginLifetimeScope(builder =>
            builder.Register(context => new Contender(context.Resolve<IServiceProvider>()))
                .As<IUnitOfWork>().InstancePerLifetimeScope());
        var second = (Contender)scope.Resolve<IUnitOfWork>();
        await using var contender = second.StartExplicitTransaction();
        second.Create(new CreateTenantRequest { Code = code, Name = "Second" });
        var failure = await Should.ThrowAsync<MongoException>(() => second.SaveChanges());
        var accessor = RootService.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var handler = executor.Services.GetRequiredService<IErrorHandler>();
        IError error;
        try
        {
            accessor.HttpContext = new DefaultHttpContext { RequestServices = scope.Resolve<IServiceProvider>() };
            if (commit)
                second.AfterFirstRead = () => first.CommitExplicitTransaction().GetAwaiter().GetResult();
            error = handler.Handle(handler.CreateUnexpectedError(failure).Build());
        }
        finally { accessor.HttpContext = previous; }

        var snapshots = new List<object>();
        if (commit)
        {
            error.Code.ShouldBe("VALIDATION_ERROR");
            error.Message.ShouldContain("租户编码已存在");
            await VerifyPersistedState("commit", "First");
        }
        else
        {
            error.Code.ShouldBe("Conflict");
            await first.DbContext.AbortTransactionAsync();
            await VerifyPersistedState("rollback", null);
            using var retry = RootService.CreateScope();
            var work = retry.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Create(new CreateTenantRequest { Code = code, Name = "Retry" });
            await work.SaveChanges();
            await VerifyPersistedState("retry", "Retry");
        }
        await TestExtensions.WriteBusinessEvidence(nameof(PendingTenantCodeIsDuplicateOnlyAfterTheOtherCreatorCommits),
            new { code, commit, errorCode = error.Code, error.Message, snapshots });

        async Task VerifyPersistedState(string phase, string? name)
        {
            using var check = RootService.CreateScope();
            var db = check.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
            var tenant = await db.Collection<Tenant>().Find(x => x.Code == code).SingleOrDefaultAsync();
            var roles = await db.Collection<Role>().Find(x => x.TenantCode == code).ToListAsync();
            var selection = await db.Collection<DefaultRoleSelection>().Find(x => x.TenantCode == code).SingleOrDefaultAsync();
            var codes = roles.Select(x => x.Code).Order().ToArray();
            var selected = roles.SingleOrDefault(x => x.Id == selection?.RoleId)?.Code;
            snapshots.Add(new { phase, tenant = tenant?.Name, codes, hasSelection = selection != null, selected });
            if (name == null)
            {
                tenant.ShouldBeNull();
                roles.ShouldBeEmpty();
                selection.ShouldBeNull();
                return;
            }
            tenant.ShouldNotBeNull().Name.ShouldBe(name);
            codes.ShouldBe(new[] { Role.AdminCode, Role.UserCode });
            selected.ShouldBe(Role.UserCode);
        }
    }
}
