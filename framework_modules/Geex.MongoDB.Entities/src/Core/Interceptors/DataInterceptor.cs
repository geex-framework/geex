using System.Threading.Tasks;

namespace MongoDB.Entities.Interceptors
{
    public interface IAttachIntercepted : IEntityBase
    {
        public void InterceptOnAttached();
    }

    public interface ISaveIntercepted : IEntityBase
    {
        Task InterceptOnSave(IEntityBase originalValue) => Task.CompletedTask;

        /// <summary>Appends conditions to the final update in a tracked SaveChanges.</summary>
        Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context) => Task.CompletedTask;
    }
}
