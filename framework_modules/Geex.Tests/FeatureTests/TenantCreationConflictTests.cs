using Autofac;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.MultiTenant.Api;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.Storage;
using HotChocolate;
using HotChocolate.Execution;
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
        public int Rechecks { get; private set; }
        public Action? AfterFirstRead { get; set; }

        public override IMongoCollection<T> Collection<T>()
        {
            // 首次查重时对方尚未提交. 用真实事务控制两次主库读取间的提交顺序.
            if (typeof(T) == typeof(Tenant) && AfterFirstRead != null && ++Rechecks == 2)
                AfterFirstRead();
            return base.Collection<T>();
        }
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    [InlineData(true, 5)]
    [InlineData(false, 5)]
    public async Task PendingTenantCodeIsDuplicateOnlyAfterTheOtherCreatorCommits(bool commit, int batchSize)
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
        var otherCodes = Enumerable.Range(1, batchSize - 1).Select(i => $"{code}_{i}").ToArray();
        foreach (var otherCode in otherCodes) second.Create(new CreateTenantRequest { Code = otherCode, Name = "Other" });
        second.Create(new CreateTenantRequest { Code = code, Name = "Second" });
        var rechecking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        second.TransactionAborted += () => second.AfterFirstRead = () => rechecking.TrySetResult();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var failed = Record.ExceptionAsync(async () => await second.SaveChanges());
        await rechecking.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (commit) await first.CommitExplicitTransaction();
        var failure = await failed;
        elapsed.Stop();
        if (commit) Assert.IsType<BusinessException>(failure);
        else Assert.IsAssignableFrom<MongoException>(failure);
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var handler = executor.Services.GetRequiredService<IErrorHandler>();
        var error = handler.Handle(handler.CreateUnexpectedError(failure!).Build());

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
            new { code, commit, batchSize, second.Rechecks, elapsed.ElapsedMilliseconds, errorCode = error.Code, error.Message, snapshots });
        Assert.InRange(second.Rechecks, 2, 5);

        async Task VerifyPersistedState(string phase, string? name)
        {
            using var check = RootService.CreateScope();
            var db = check.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext;
            if (otherCodes.Length > 0)
            {
                Assert.False(await db.Collection<Tenant>().Find(Builders<Tenant>.Filter.In(x => x.Code, otherCodes)).AnyAsync());
                Assert.False(await db.Collection<Role>().Find(Builders<Role>.Filter.In(x => x.TenantCode, otherCodes)).AnyAsync());
            }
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
