using System.Threading.Tasks;

namespace MongoDB.Entities.Interceptors
{
    public interface IAttachIntercepted : IEntityBase
    {
        public void InterceptOnAttached();
    }

    public interface ITrackedSaveInterceptor
    {
        /// <summary>Appends conditions to the final update in a tracked SaveChanges.</summary>
        Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context) => Task.CompletedTask;

        // A framework rule and an entity's own hook must both run when the entity supplies a business filter.
        internal ITrackedSaveInterceptor? FrameworkSaveInterceptor => null;
    }

    public interface ISaveIntercepted : IEntityBase, ITrackedSaveInterceptor
    {
        Task InterceptOnSave(IEntityBase originalValue);
    }
}
