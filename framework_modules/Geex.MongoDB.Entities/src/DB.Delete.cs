using MongoDB.Driver;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Bson.Serialization;
using MongoDB.Entities.Utilities;
using MongoDB.Entities.Exceptions;
using MongoDB.Entities.Interceptors;

#pragma warning disable 618

namespace MongoDB.Entities
{
    public static partial class DB
    {
        private static readonly int deleteBatchSize = 100000;
        private static readonly MethodInfo DeleteCascadingAsyncMethod = typeof(DB).GetMethod(nameof(DeleteCascadingAsync), BindingFlags.Static | BindingFlags.NonPublic)!;

        internal static Task<long> DeleteDocumentsAsync(Type rootType, IEnumerable<string> ids, DbContext dbContext,
            CancellationToken cancellation, TrackedSaveContext revision = null)
            => (Task<long>)DeleteCascadingAsyncMethod.MakeGenericMethodFast(rootType)
                .Invoke(null, [ids, dbContext, cancellation, revision])!;

        private static async Task<long> DeleteCascadingAsync<T>(IEnumerable<string> ids, DbContext dbContext,
            CancellationToken cancellation, TrackedSaveContext revision = null) where T : IEntityBase
        {
            var collection = dbContext?.Collection<T>() ?? Collection<T>();
            var filter = Filter<T>().In(x => x.Id, ids);
            if (revision != null)
                filter &= RevisionSaveInterceptor.Match(revision.Type.RevisionElementName!, revision.ExpectedRevision);
            var session = dbContext?.Session;
            DeleteResult result;
            try
            {
                result = session == null
                    ? await collection.DeleteManyAsync(filter, cancellationToken: cancellation)
                    : await collection.DeleteManyAsync(session, filter, null, cancellation);
            }
            catch (MongoException error) when (revision != null && error is MongoCommandException { Code: 112 }
                or MongoWriteException { WriteError.Code: 112 })
            {
                throw new RevisionConflictException(revision.Type.EntityType, revision.Entity.Id, revision.ExpectedRevision, error);
            }
            if (revision != null && result.DeletedCount != 1)
                throw new RevisionConflictException(revision.Type.EntityType, revision.Entity.Id, revision.ExpectedRevision);

            if (typeof(T).IsAssignableTo<FileEntity>())
            {
                var chunks = dbContext?.Collection<FileChunk>() ?? Collection<FileChunk>();
                var byFile = Filter<FileChunk>().In(x => x.FileId, ids);
                if (session == null) await chunks.DeleteManyAsync(byFile, cancellationToken: cancellation);
                else await chunks.DeleteManyAsync(session, byFile, null, cancellation);
            }

            if (dbContext != null)
                dbContext.Detach(typeof(T), ids);
            return result.DeletedCount;
        }

        /// <summary>
        /// Deletes a single entity from MongoDB.
        /// <para>HINT: If this entity is referenced by one-to-many/many-to-many relationships, those references are also deleted.</para>
        /// </summary>
        /// <typeparam name="T">Any class that implements IEntity</typeparam>
        /// <param name="id">The Id of the entity to delete</param>
        /// <param name = "session" >An optional session if using within a transaction</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public static async Task<long> DeleteAsync<T>(string id, DbContext dbContext = null, CancellationToken cancellation = default) where T : IEntityBase
        {
            dbContext?.ThrowIfCancellationNotSupported(cancellation);
            var rootType = typeof(T).GetRootBsonClassMap().ClassType;
            return await DeleteDocumentsAsync(rootType, [id], dbContext, cancellation);
        }

        /// <summary>
        /// Deletes a single entity from MongoDB.
        /// <para>HINT: If this entity is referenced by one-to-many/many-to-many relationships, those references are also deleted.</para>
        /// </summary>
        /// <typeparam name="T">Any class that implements IEntity</typeparam>
        /// <param name="type"></param>
        /// <param name="id">The Id of the entity to delete</param>
        /// <param name="dbContext"></param>
        /// <param name="cancellation">An optional cancellation token</param>
        /// <param name = "session" >An optional session if using within a transaction</param>
        public static async Task<long> DeleteAsync(Type type, string id, DbContext dbContext = null,
            CancellationToken cancellation = default)
        {
            dbContext?.ThrowIfCancellationNotSupported(cancellation);
            var rootType = type.GetRootBsonClassMap().ClassType;
            return await DeleteDocumentsAsync(rootType, [id], dbContext, cancellation);
        }

        /// <summary>
        /// Deletes matching entities with an expression
        /// <para>HINT: If the expression matches more than 100,000 entities, they will be deleted in batches of 100k.</para>
        /// <para>HINT: If these entities are referenced by one-to-many/many-to-many relationships, those references are also deleted.</para>
        /// </summary>
        /// <typeparam name="T">Any class that implements IEntity</typeparam>
        /// <param name="expression">A lambda expression for matching entities to delete.</param>
        /// <param name = "session" >An optional session if using within a transaction</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public static async Task<long> DeleteAsync<T>(Expression<Func<T, bool>> expression, DbContext dbContext = null, CancellationToken cancellation = default) where T : IEntityBase
        {
            dbContext?.ThrowIfCancellationNotSupported(cancellation);

            long deletedCount = 0;

            var cursor = await new Find<T, string>(dbContext)
                               .Match(expression)
                               .Project(e => e.Id)
                               .Option(o => o.BatchSize = deleteBatchSize)
                               .ExecuteCursorAsync(cancellation)
                               .ConfigureAwait(false);

            using (cursor)
            {
                while (await cursor.MoveNextAsync(cancellation).ConfigureAwait(false))
                {
                    if (cursor.Current.Any())
                    {
                        var toDeletes = cursor.Current;
                        deletedCount += await DeleteDocumentsAsync(typeof(T).GetRootBsonClassMap().ClassType, toDeletes, dbContext, cancellation);
                    }
                }
            }

            return deletedCount;
        }

        public static async Task<long> DeleteTypedAsync<T>(DbContext dbContext = null, CancellationToken cancellation = default) where T : IEntityBase
        {
            dbContext?.ThrowIfCancellationNotSupported(cancellation);

            long deletedCount = 0;

            var cursor = await new Find<T, string>(dbContext)
                               .Project(e => e.Id)
                               .Option(o => o.BatchSize = deleteBatchSize)
                               .ExecuteCursorAsync(cancellation)
                               .ConfigureAwait(false);

            using (cursor)
            {
                while (await cursor.MoveNextAsync(cancellation).ConfigureAwait(false))
                {
                    if (cursor.Current.Any())
                    {
                        var toDeletes = cursor.Current;
                        deletedCount += await DeleteDocumentsAsync(typeof(T).GetRootBsonClassMap().ClassType, toDeletes, dbContext, cancellation);
                    }
                }
            }

            return deletedCount;
        }

        /// <summary>
        /// Deletes entities using a collection of Ids
        /// <para>HINT: If more than 100,000 Ids are passed in, they will be processed in batches of 100k.</para>
        /// <para>HINT: If these entities are referenced by one-to-many/many-to-many relationships, those references are also deleted.</para>
        /// </summary>
        /// <typeparam name="T">Any class that implements IEntity</typeparam>
        /// <param name="ids">An IEnumerable of entity Ids</param>
        /// <param name = "session" > An optional session if using within a transaction</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public static async Task<long> DeleteAsync<T>(IEnumerable<string> ids, DbContext dbContext = null, CancellationToken cancellation = default) where T : IEntityBase
        {
            dbContext?.ThrowIfCancellationNotSupported(cancellation);

            if (ids.Count() <= deleteBatchSize)
                return await DeleteCascadingAsync<T>(ids, dbContext, cancellation).ConfigureAwait(false);

            long deletedCount = 0;

            foreach (var batch in ids.ToBatches(deleteBatchSize))
            {
                deletedCount += await DeleteDocumentsAsync(typeof(T).GetRootBsonClassMap().ClassType, batch, dbContext, cancellation);
            }

            return deletedCount;
        }
    }
}
