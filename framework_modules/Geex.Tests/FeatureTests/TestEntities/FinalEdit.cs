using Geex.Storage;
using MongoDB.Entities;
using MongoDB.Entities.Interceptors;

namespace Geex.Tests.FeatureTests.TestEntities;

internal sealed class FinalEdit : Entity<FinalEdit>, ISaveIntercepted
{
    internal required Action Edit { get; init; }

    public Task InterceptOnSave(IEntityBase originalValue)
    {
        Edit();
        return Task.CompletedTask;
    }
}
