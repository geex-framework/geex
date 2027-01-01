using Geex.MultiTenant;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Tests.FeatureTests;

public sealed class TenantAttachmentRecord : Entity<TenantAttachmentRecord>, ITenantFilteredEntity, IRevisioned
{
    public string? TenantCode { get; set; }
    public string Revision { get; set; } = null!;
}

[Collection(nameof(TestsCollection))]
public sealed class TenantAttachmentTests(TestApplicationFactory factory) : TestsBase(factory)
{
    public enum HostCode { Missing, Null, Empty }

    [Theory]
    [InlineData(HostCode.Missing, false)]
    [InlineData(HostCode.Missing, true)]
    [InlineData(HostCode.Null, false)]
    [InlineData(HostCode.Null, true)]
    [InlineData(HostCode.Empty, false)]
    [InlineData(HostCode.Empty, true)]
    public async Task ReadingHostRecordsPreservesTenantAndRevision(HostCode code, bool scalar)
    {
        var original = await SeedHost(code);
        var id = original["_id"].ToString()!;
        using var read = RootService.CreateScope();
        using var host = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("");
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var query = work.Query<TenantAttachmentRecord>().Where(x => x.Id == id);
        var record = scalar ? query.Single() : Assert.Single(query.ToList());
        await work.SaveChanges();

        Assert.Equal(original, await ReadDocument(id));
        Assert.Equal(code == HostCode.Empty ? "" : null, record.TenantCode);
    }

    [Fact]
    public async Task SnapshotProtectsHostRecordWithoutModifiedOn()
    {
        var original = await SeedHost(HostCode.Null, omitModifiedOn: true);
        var id = original["_id"].ToString()!;
        using var read = RootService.CreateScope();
        using var host = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("");
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var record = Assert.Single(work.Query<TenantAttachmentRecord>().Where(x => x.Id == id).ToList());
        Assert.Equal(default, record.ModifiedOn);
        await work.SaveChanges();

        Assert.Equal(original, await ReadDocument(id));
        Assert.Null(record.TenantCode);
    }

    [Theory]
    [InlineData(HostCode.Missing)]
    [InlineData(HostCode.Null)]
    [InlineData(HostCode.Empty)]
    public async Task AttachingSavedHostRecordInAnotherTenantPreservesItsOwner(HostCode code)
    {
        var original = await SeedHost(code);
        var id = original["_id"].ToString()!;
        var source = ScopedService.GetRequiredService<IUnitOfWork>();
        var record = source.Query<TenantAttachmentRecord>().AsNoTracking().Single(x => x.Id == id);
        using var target = RootService.CreateScope();
        using var tenant = target.ServiceProvider.GetRequiredService<ICurrentTenant>().Change("other");
        var work = target.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Attach(record);
        Assert.Equal(code == HostCode.Empty ? "" : null, record.TenantCode);
        work.DbContext.UpdateDbDataCache(record);
        await work.SaveChanges();

        Assert.Equal(original, await ReadDocument(id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttachingNewRecordAssignsCurrentTenant(bool preassignedId)
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change("owner");
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var record = new TenantAttachmentRecord();
        if (preassignedId) ((IEntityBase)record).Id = ObjectId.GenerateNewId().ToString();
        work.Attach(record);
        Assert.Equal("owner", record.TenantCode);
        await work.SaveChanges();

        Assert.Equal("owner", (await ReadDocument(record.Id))["TenantCode"].AsString);
    }

    [Fact]
    public async Task ExplicitSetTenantCanAssignSavedHostRecord()
    {
        var original = await SeedHost(HostCode.Null);
        var id = original["_id"].ToString()!;
        using var read = RootService.CreateScope();
        var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var record = work.Query<TenantAttachmentRecord>().Single(x => x.Id == id);
#pragma warning disable CS0618
        ((ITenantFilteredEntity)record).SetTenant("assigned");
#pragma warning restore CS0618
        await work.SaveChanges();

        Assert.Equal("assigned", (await ReadDocument(id))["TenantCode"].AsString);
    }

    private async Task<BsonDocument> SeedHost(HostCode code, bool omitModifiedOn = false)
    {
        using var host = ScopedService.GetRequiredService<ICurrentTenant>().Change("");
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var record = work.Attach(new TenantAttachmentRecord());
        await work.SaveChanges();
        var builder = Builders<TenantAttachmentRecord>.Update;
        var update = code == HostCode.Missing
            ? builder.Unset(x => x.TenantCode)
            : builder.Set(x => x.TenantCode, code == HostCode.Null ? null : "");
        if (omitModifiedOn) update = update.Unset(x => x.ModifiedOn);
        await work.DbContext.Collection<TenantAttachmentRecord>().UpdateOneAsync(x => x.Id == record.Id, update);
        return await ReadDocument(record.Id);
    }

    private Task<BsonDocument> ReadDocument(string id) =>
        ScopedService.GetRequiredService<IUnitOfWork>().DbContext.DefaultDb
            .GetCollection<BsonDocument>(nameof(TenantAttachmentRecord))
            .Find(Builders<BsonDocument>.Filter.Eq("_id", ObjectId.Parse(id))).SingleAsync();
}
