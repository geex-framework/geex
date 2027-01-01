using Geex.Storage;
using Geex.Validation;
using MediatX;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Exceptions;
using MongoDB.Entities.Interceptors;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class UnitOfWorkSaveTests(TestApplicationFactory factory) : TestsBase(factory)
{
    public sealed record SaveEvent(Action<IUnitOfWork> Apply) : IEvent;

    public sealed class SaveEventHandler(IUnitOfWork work) : IEventHandler<SaveEvent>
    {
        public Task Handle(SaveEvent notification, CancellationToken cancellationToken)
        {
            notification.Apply(work);
            return Task.CompletedTask;
        }
    }

    private sealed class PlainEntry : Entity<PlainEntry> { }

    private sealed class ConditionalEntry : Entity<ConditionalEntry>, ISaveIntercepted
    {
        public string Status { get; set; } = "closed";

        public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
        {
            if (originalValue != null)
                context.AddUpdateFilter(Builders<ConditionalEntry>.Filter.Eq(x => x.Status, "pending"));
            return Task.CompletedTask;
        }
    }

    private sealed class VersionedEntry : Entity<VersionedEntry>, IRevisioned, ISaveIntercepted
    {
        public string Revision { get; set; } = "";
        public string Name { get; set; } = "";
        internal Action? Saving { get; set; }
        internal Action? Validating { get; set; }
        internal List<string> Calls { get; } = [];

        public Task InterceptOnSave(IEntityBase originalValue)
        {
            Calls.Add("saving");
            Saving?.Invoke();
            return Task.CompletedTask;
        }

        public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
        {
            Calls.Add("conditions");
            return Task.CompletedTask;
        }

        public override Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            Calls.Add($"validate {Name}");
            Validating?.Invoke();
            return Task.FromResult(ValidationResult.Success);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreSaveEventInitializesRevisionWithOrWithoutEarlierInterceptors(bool alreadyIntercepted)
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        if (alreadyIntercepted) work.Attach(new VersionedEntry());
        var late = new VersionedEntry { Name = "late" };
        var preSaves = 0;
        work.PreSaveChanges += () =>
        {
            preSaves++;
            work.DbContext.DomainEvents.Enqueue(new SaveEvent(uow => uow.Attach(late)));
            return Task.CompletedTask;
        };

        await work.SaveChanges();

        preSaves.ShouldBe(1);
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<VersionedEntry>().Single(x => x.Id == late.Id);
        saved.Revision.ShouldNotBeNullOrEmpty();
        saved.Revision.ShouldBe(late.Revision);
        late.Calls.ShouldBe(new[] { "saving", "conditions", "validate late" });
    }

    [Fact]
    public async Task HooksAndEventsCanAddAndReplaceEntitiesBeforeFinalValidation()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var first = work.Attach(new VersionedEntry { Name = "initial" });
        var second = new VersionedEntry { Name = "second" };
        var replacement = new VersionedEntry { Name = "replacement" };
        first.Saving = () => first.AddDomainEvent(new SaveEvent(uow => uow.Attach(second)));
        second.Saving = () => second.AddDomainEvent(new SaveEvent(uow =>
        {
            first.Name = "final";
            uow.DbContext.Detach(second);
            ((IEntityBase)replacement).Id = second.Id;
            uow.Attach(replacement);
        }));

        await work.SaveChanges();

        first.Calls.ShouldBe(new[] { "saving", "conditions", "validate final" });
        second.Calls.ShouldBe(new[] { "saving", "conditions" });
        replacement.Calls.ShouldBe(new[] { "saving", "conditions", "validate replacement" });
        work.DbContext.DomainEvents.ShouldBeEmpty();
        using var read = RootService.CreateScope();
        var entries = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<VersionedEntry>();
        entries.Single(x => x.Id == first.Id).Name.ShouldBe("final");
        entries.Single(x => x.Id == second.Id).Name.ShouldBe("replacement");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EventLoadedUpdateChecksTheOriginalRevisionAndRollsBackOnConflict(bool stale)
    {
        using var seed = RootService.CreateScope();
        var writer = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var entry = writer.Attach(new VersionedEntry { Name = "original" });
        await writer.SaveChanges();
        var initialRevision = entry.Revision;
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var other = work.Attach(new PlainEntry());
        work.PreSaveChanges += () =>
        {
            other.AddDomainEvent(new SaveEvent(uow =>
            {
                var loaded = uow.Query<VersionedEntry>().Single(x => x.Id == entry.Id);
                loaded.Name = "edited";
                if (stale)
                    writer.DbContext.Collection<VersionedEntry>().UpdateOne(x => x.Id == entry.Id,
                        Builders<VersionedEntry>.Update.Set(x => x.Revision, "winner"));
            }));
            return Task.CompletedTask;
        };

        if (stale)
        {
            var conflict = await Should.ThrowAsync<RevisionConflictException>(() => work.SaveChanges());
            conflict.ExpectedRevision.ShouldBe(initialRevision);
        }
        else
            await work.SaveChanges();

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = check.Query<VersionedEntry>().Single(x => x.Id == entry.Id);
        saved.Name.ShouldBe(stale ? "original" : "edited");
        saved.Revision.ShouldNotBe(initialRevision);
        if (stale) saved.Revision.ShouldBe("winner");
        check.Query<PlainEntry>().Any(x => x.Id == other.Id).ShouldBe(!stale);
    }

    [Fact]
    public async Task EventLoadedEntryMustMatchItsBusinessConditionWithoutRevision()
    {
        using var seed = RootService.CreateScope();
        var writer = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var entry = writer.Attach(new ConditionalEntry());
        await writer.SaveChanges();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var source = work.Attach(new VersionedEntry());
        source.Saving = () => source.AddDomainEvent(new SaveEvent(uow =>
            uow.Query<ConditionalEntry>().Single(x => x.Id == entry.Id).Status = "approved"));

        var conflict = await Should.ThrowAsync<OptimisticConcurrencyException>(() => work.SaveChanges());
        conflict.EntityId.ShouldBe(entry.Id);

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        check.Query<ConditionalEntry>().Single(x => x.Id == entry.Id).Status.ShouldBe("closed");
        check.Query<VersionedEntry>().Any(x => x.Id == source.Id).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidationCanReadAnotherRecordButCannotAddItToTheWriteSet(bool edit)
    {
        using var seed = RootService.CreateScope();
        var writer = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var entry = writer.Attach(new VersionedEntry { Name = "original" });
        await writer.SaveChanges();
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        VersionedEntry? loaded = null;
        var subject = work.Attach(new VersionedEntry());
        subject.Validating = () =>
        {
            loaded = work.Query<VersionedEntry>().Single(x => x.Id == entry.Id);
            if (edit) loaded.Name = "late";
        };

        if (edit)
            await Should.ThrowAsync<InvalidOperationException>(() => work.SaveChanges());
        else
            await work.SaveChanges();
        loaded.ShouldNotBeNull().Calls.ShouldBeEmpty();

        using var read = RootService.CreateScope();
        var entries = read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<VersionedEntry>();
        entries.Single(x => x.Id == entry.Id).Revision.ShouldBe(entry.Revision);
        entries.Any(x => x.Id == subject.Id).ShouldBe(!edit);
    }

    [Fact]
    public async Task UnsupportedRevisionWriteFailsBeforeDeferredDeletion()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.DbContext.SupportTransaction = false;
        var keep = work.Attach(new PlainEntry());
        await work.SaveChanges();
        await keep.DeleteAsync();
        var late = work.Attach(new VersionedEntry());

        await Should.ThrowAsync<InvalidOperationException>(() => work.SaveChanges());

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        check.Query<PlainEntry>().Any(x => x.Id == keep.Id).ShouldBeTrue();
        check.Query<VersionedEntry>().Any(x => x.Id == late.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task UnpreparedRevisionCannotFallBackToAnOrdinaryWrite()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var other = work.Attach(new PlainEntry());
        var late = new VersionedEntry();
        work.Attach(new VersionedEntry { Validating = () => work.Attach(late) });

        await Should.ThrowAsync<InvalidOperationException>(() => work.SaveChanges());

        using var read = RootService.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        check.Query<PlainEntry>().Any(x => x.Id == other.Id).ShouldBeFalse();
        check.Query<VersionedEntry>().Any(x => x.Id == late.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task FailureInRequiredEventsNotifiesRollbackOnceBeforeWriting()
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var entry = work.Attach(new VersionedEntry());
        var rollbacks = 0;
        var commits = 0;
        work.DbContext.RequireDomainEventSuccess = true;
        work.DbContext.TransactionAborted += () => rollbacks++;
        work.DbContext.AfterSave(entry, () => { commits++; return Task.CompletedTask; });
        entry.AddDomainEvent(new SaveEvent(_ => throw new InvalidOperationException("required event failed")));

        var error = await Should.ThrowAsync<InvalidOperationException>(() => work.SaveChanges());

        error.Message.ShouldContain("required event failed");
        work.DbContext.Session.IsInTransaction.ShouldBeFalse();
        await Should.ThrowAsync<InvalidOperationException>(() => work.SaveChanges());
        rollbacks.ShouldBe(1);
        commits.ShouldBe(0);
        using var read = RootService.CreateScope();
        read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<VersionedEntry>().Any(x => x.Id == entry.Id).ShouldBeFalse();
    }
}
