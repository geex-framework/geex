using System.Threading;
using System.Threading.Tasks;

namespace MongoDB.Entities.Interceptors
{
    public interface IAttachIntercepted : IEntityBase
    {
        public void InterceptOnAttached();
    }

    /// <summary>Identifies an occupied field when a conditional write reports a duplicate without an index pattern.</summary>
    public interface IDuplicateKeyResolver : IEntityBase
    {
        Task<string?> ResolveDuplicateFieldAsync(DbContext context, CancellationToken cancellation);
    }

    public interface ISaveIntercepted : IEntityBase
    {
        Task InterceptOnSave(IEntityBase originalValue) => Task.CompletedTask;

        /// <summary>Appends conditions to the final update in a tracked SaveChanges.</summary>
        Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context) => Task.CompletedTask;
    }
}
