using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Entities.Core.Comparers;
using MongoDB.Entities.Exceptions;
using MongoDB.Entities.Interceptors;
using MongoDB.Entities.Utilities;

using Nito.Disposables;

using ReadConcern = MongoDB.Driver.ReadConcern;
using WriteConcern = MongoDB.Driver.WriteConcern;

namespace MongoDB.Entities
{
    /// <summary>
    /// Represents a transaction used to carry out inter-related write operations.
    /// <para>TIP: Remember to always call .Dispose() after use or enclose in a 'Using' statement.</para>
    /// <para>IMPORTANT: Use the methods on this transaction to perform operations and not the methods on the DB class.</para>
    /// </summary>
    public partial class DbContext : IDisposable
    {
        static DbContext()
        {
            // Initialize static resources if needed
            //TypeAdapterConfig.GlobalSettings.Default.Settings.ShouldMapMember.Add((model, side) =>
            //    model.SetterModifier.HasFlag(AccessModifier.Public | AccessModifier.Protected | AccessModifier.Internal) && !model.Type.IsValueType);
            //var assembly = Assembly.GetAssembly(typeof(DeepClonerExtensions));
            //var deepClonerSafeTypes = assembly.GetType("Force.DeepCloner.Helpers.DeepClonerSafeTypes");
            //var knownTypesField = deepClonerSafeTypes.GetField("KnownTypes", BindingFlags.Static | BindingFlags.NonPublic);
            //var knownTypes = (ConcurrentDictionary<Type, bool>)knownTypesField.GetValue(null);
            //knownTypes.TryAdd(typeof(DbContext), true);
            //knownTypes.TryAdd(typeof(IQueryable), true);
        }
        protected internal IClientSessionHandle
            session; //this will be set by Transaction class when inherited. otherwise null.

        public IClientSessionHandle Session
        {
            get => session;
        }
        public IMongoDatabase DefaultDb => DB.DefaultDb;

        public ILogger<DbContext> Logger
        {
            get
            {
                if (field != null) return field;
                try { return field = (this.ServiceProvider?.GetService<ILogger<DbContext>>() ?? NullLogger<DbContext>.Instance); }
                catch (ObjectDisposedException) { return field = NullLogger<DbContext>.Instance; }
            }
        }

        /// <summary>
        /// 过滤器集合<br/>
        /// key = 被过滤的标记接口类型<br/>
        /// value = 过滤器工厂方法
        /// </summary>
        public static ConcurrentDictionary<Type, Func<IServiceProvider, IDataFilter>> StaticDataFilters { get; } = new()
        {
        };

        private ConcurrentDictionary<Type, IDataFilter> _dataFilters;
        /// <summary>
        /// static interceptors shortcut property.
        /// </summary>
        public ConcurrentDictionary<Type, IDataFilter> DataFilters
        {
            get
            {
                return _dataFilters ??= new(StaticDataFilters.ToDictionary(x => x.Key, x => x.Value(this.ServiceProvider)));
            }
        }

        /// <summary>
        /// Instantiates and begins a transaction.
        /// </summary>
        /// <param name="serviceProvider"></param>
        /// <param name="database">The name of the database to use for this transaction. default db is used if not specified</param>
        /// <param name="transactional"></param>
        /// <param name="options">Client session options for this transaction</param>
        public DbContext(IServiceProvider serviceProvider = default, string database = default,
            ClientSessionOptions? options = null, bool entityTrackingEnabled = true)
        {
            this.ServiceProvider = serviceProvider;
            EntityTrackingEnabled = entityTrackingEnabled;
            var mongoClient = DB.Database(database).Client;
            this.session = mongoClient.StartSession(options ?? DefaultSessionOptions);
            var topology = mongoClient.Cluster.Description.Type;
            this.SupportTransaction = topology is ClusterType.ReplicaSet or ClusterType.Sharded;
        }

        public bool SupportTransaction { get; set; }

        public IServiceProvider ServiceProvider { get; }
        public bool EntityTrackingEnabled { get; internal set; }

        /// <summary>
        /// Gets an accurate count of how many entities are matched for a given expression/filter in the transaction scope.
        /// </summary>
        /// <typeparam name="T">The entity type to get the count for</typeparam>
        /// <param name="expression">A lambda expression for getting the count for a subset of the data</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<long> CountAsync<T>(Expression<Func<T, bool>> expression,
            CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.CountAsync(expression, this, cancellation);
        }

        public virtual void RemoveDataFilters(params Type[] filteredInterfaces)
        {
            foreach (var filterInterface in filteredInterfaces)
            {
                DataFilters.Remove(filterInterface, out _);
            }
        }

        public virtual IDisposable DisableDataFilters(params Type[] filteredInterfaces)
        {
            var disabledFilters = new ConcurrentDictionary<Type, IDataFilter>();
            foreach (var filterInterface in filteredInterfaces)
            {
                if (DataFilters.TryRemove(filterInterface, out var disabledDataFilter) && disabledDataFilter is not null)
                {
                    disabledFilters.TryAdd(filterInterface, disabledDataFilter);
                }
            }
            return new FilterDisabledContext(this, disabledFilters);
        }

        public virtual IDisposable DisableAllDataFilters()
        {
            var context = new FilterDisabledContext(this, new ConcurrentDictionary<Type, IDataFilter>(DataFilters));
            DataFilters.Clear();
            return context;
        }

        public virtual void RegisterDataFilters(params IDataFilter[] dataFilters)
        {
            foreach (var dataFilter in dataFilters)
            {
                var filterType = dataFilter.GetType();
                // bug:这里只找了两层, 需要优化
                DataFilters.AddOrUpdate(filterType.GenericTypeArguments.ElementAtOrDefault(0) ?? filterType.BaseType.GenericTypeArguments.ElementAtOrDefault(0), dataFilter, (_, _) => dataFilter);
            }
        }

        public static void RemoveDataFiltersForAll(params Type[] filteredInterfaces)
        {
            foreach (var filterInterface in filteredInterfaces)
            {
                StaticDataFilters.Remove(filterInterface, out _);
            }
        }

        public virtual T AttachNoTracking<T>(T entity) where T : IEntityBase
        {
            if (entity == null)
            {
                return default(T);
            }
            var isNew = entity.Id == default;
            if (isNew)
            {
                entity.Id = entity.GenerateNewId().ToString();
                entity.CreatedOn = DateTimeOffset.Now;
            }
            entity.DbContext = this;
            return entity;
        }
        public virtual IEnumerable<T> AttachNoTracking<T>(IEnumerable<T> entities) where T : IEntityBase
        {
            return entities.Select(this.AttachNoTracking).ToList();
        }

        public virtual T Attach<T>(T entity) where T : IEntityBase
        {
            if (!this.EntityTrackingEnabled)
            {
                return this.AttachNoTracking(entity);
            }

            var isNew = entity.Id == default;
            var now = DateTimeOffset.Now;
            if (isNew)
            {
                entity.Id = entity.GenerateNewId().ToString();
                entity.CreatedOn = now;
            }

            var rootType = entity.GetType().GetRootBsonClassMap().ClassType;
            if (this.MemoryDataCache[rootType].TryGetValue(entity.Id, out var existed))
            {
                return existed.CastEntity<T>();
            }
            else
            {
                //if (this.MemoryDataCache[rootType].Count > 10000)
                //{
                //throw new NotSupportedException("Queryable Api不支持数量过多的Entity查询/写入, 请考虑使用原生Api");
                //}
                this.MemoryDataCache[rootType].TryAdd(entity.Id, entity);
                entity.DbContext = this;
                if (entity is IAttachIntercepted intercepted)
                {
                    intercepted.InterceptOnAttached();
                }
                return entity;
            }
        }
        /// <summary>
        /// 本地内存缓存
        /// </summary>
        public DbContextCache MemoryDataCache { get; set; } = new();
        /// <summary>
        /// 本地内存缓存(数据库值)
        /// </summary>
        public DbContextCache DbDataCache { get; set; } = new();

        public virtual IEnumerable<T> Attach<T>(IEnumerable<T> entities) where T : IEntityBase
        {
            return entities.Select(this.Attach).ToList();
        }
        public virtual List<T> Attach<T>(List<T> entities) where T : IEntityBase
        {
            entities.ReplaceWhile(x => true, this.Attach);
            return entities;
        }
        /// <summary>
        /// Gets an accurate count of how many total entities are in the collection for a given entity type in the transaction scope.
        /// </summary>
        /// <typeparam name="T">The entity type to get the count for</typeparam>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<long> CountAsync<T>(CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.CountAsync<T>(_ => true, this, cancellation);
        }

        /// <summary>
        /// Gets an accurate count of how many total entities are in the collection for a given entity type in the transaction scope.
        /// </summary>
        /// <typeparam name="T">The entity type to get the count for</typeparam>
        /// <param name="filter">A filter definition</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<long> CountAsync<T>(FilterDefinition<T> filter, CancellationToken cancellation = default)
            where T : IEntityBase
        {
            return DB.CountAsync(filter, this, cancellation);
        }

        /// <summary>
        /// Gets an accurate count of how many total entities are in the collection for a given entity type in the transaction scope.
        /// </summary>
        /// <typeparam name="T">The entity type to get the count for</typeparam>
        /// <param name="filter">f => f.Eq(x => x.Prop, Value) &amp; f.Gt(x => x.Prop, Value)</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<long> CountAsync<T>(Func<FilterDefinitionBuilder<T>, FilterDefinition<T>> filter,
            CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.CountAsync(filter, this, cancellation);
        }

        /// <summary>
        /// Starts an update command for the given entity type in the transaction scope.
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        public virtual Update<T> Update<T>() where T : IEntityBase
        {
            return new Update<T>(session);
        }

        /// <summary>
        /// Starts a find command for the given entity type in the transaction scope.
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        [Obsolete("使用Queryable")]
        public virtual Find<T> Find<T>() where T : IEntityBase
        {
            return new Find<T>(this);
        }

        /// <summary>
        /// Starts a find command with projection support for the given entity type in the transaction scope.
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        /// <typeparam name="TProjection">The type of the end result</typeparam>
        public virtual Find<T, TProjection> Find<T, TProjection>() where T : IEntityBase
        {
            return new Find<T, TProjection>(this);
        }

        /// <summary>
        /// Exposes the MongoDB collection for the given entity type as IAggregateFluent in order to facilitate Fluent queries in the transaction sope.
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        /// <param name="options">The options for the aggregation. This is not required.</param>
        public virtual IAggregateFluent<T> Fluent<T>(AggregateOptions options = null) where T : IEntityBase
        {
            return DB.Fluent<T>(options, session);
        }

        /// <summary>
        /// Exposes the MongoDB collection for the given entity type as IQueryable in order to facilitate LINQ queries in the transaction scope.
        /// </summary>
        /// <param name="options">The aggregate options</param>
        /// <typeparam name="T">The type of entity</typeparam>
        public virtual IQueryable<T> Query<T>(AggregateOptions options = null) where T : IEntityBase
        {
            var entityType = typeof(T).GetRootBsonClassMap().ClassType;
            if (typeof(T).IsInterface)
            {
                return (IQueryable<T>)this.Query(entityType);
            }

            var query = this.Query(entityType);
            if (entityType != typeof(T))
            {
                query = query.OfType<T>();
            }
            return (IQueryable<T>)query;
        }

        static MethodInfo DbQueryableMethod = typeof(DB).GetMethod(nameof(DB.Queryable));
        /// <summary>
        /// Exposes the MongoDB collection for the given entity type as IQueryable in order to facilitate LINQ queries in the transaction scope.
        /// </summary>
        /// <param name="options">The aggregate options</param>
        public virtual IQueryable Query(Type entityType, AggregateOptions options = null)
        {
            if (entityType.IsInterface)
            {
                return this.Query(entityType.GetRootBsonClassMap().ClassType);
            }

            return DbQueryableMethod.MakeGenericMethodFast(entityType).Invoke(null, [options, this]).As<IQueryable>();
        }

        public virtual IMongoCollection<T> Collection<T>() where T : IEntityBase
        {
            return DB.Collection<T>();
        }

        /// <summary>
        /// Executes an aggregation pipeline in the transaction scope by supplying a 'Template' object.
        /// Gets a cursor back as the result.
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        /// <typeparam name="TResult">The type of the resulting objects</typeparam>
        /// <param name="template">A 'Template' object with tags replaced</param>
        /// <param name="options">The options for the aggregation. This is not required.</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<IAsyncCursor<TResult>> PipelineCursorAsync<T, TResult>(TemplateQuery<T, TResult> template,
            AggregateOptions options = null, CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.PipelineCursorAsync(template, options, session, cancellation);
        }

        /// <summary>
        /// Executes an aggregation pipeline in the transaction scope by supplying a 'Template' object.
        /// Gets a list back as the result.
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        /// <typeparam name="TResult">The type of the resulting objects</typeparam>
        /// <param name="template">A 'Template' object with tags replaced</param>
        /// <param name="options">The options for the aggregation. This is not required.</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<List<TResult>> PipelineAsync<T, TResult>(TemplateQuery<T, TResult> template,
            AggregateOptions options = null, CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.PipelineAsync(template, options, session, cancellation);
        }

        /// <summary>
        /// Executes an aggregation pipeline in the transaction scope by supplying a 'Template' object.
        /// Gets a single or default value as the result.
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        /// <typeparam name="TResult">The type of the resulting objects</typeparam>
        /// <param name="template">A 'Template' object with tags replaced</param>
        /// <param name="options">The options for the aggregation. This is not required.</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<TResult> PipelineSingleAsync<T, TResult>(TemplateQuery<T, TResult> template,
            AggregateOptions options = null, CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.PipelineSingleAsync(template, options, session, cancellation);
        }

        /// <summary>
        /// Executes an aggregation pipeline in the transaction scope by supplying a 'Template' object.
        /// Gets the first or default value as the result.
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        /// <typeparam name="TResult">The type of the resulting objects</typeparam>
        /// <param name="template">A 'Template' object with tags replaced</param>
        /// <param name="options">The options for the aggregation. This is not required.</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<TResult> PipelineFirstAsync<T, TResult>(TemplateQuery<T, TResult> template,
            AggregateOptions options = null, CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.PipelineFirstAsync(template, options, session, cancellation);
        }

        /// <summary>
        /// Start a fluent aggregation pipeline with a $GeoNear stage with the supplied parameters in the transaction scope.
        /// </summary>
        /// <param name="NearCoordinates">The coordinates from which to find documents from</param>
        /// <param name="DistanceField">x => x.Distance</param>
        /// <param name="Spherical">Calculate distances using spherical geometry or not</param>
        /// <param name="MaxDistance">The maximum distance in meters from the center point that the documents can be</param>
        /// <param name="MinDistance">The minimum distance in meters from the center point that the documents can be</param>
        /// <param name="Limit">The maximum number of documents to return</param>
        /// <param name="Query">Limits the results to the documents that match the query</param>
        /// <param name="DistanceMultiplier">The factor to multiply all distances returned by the query</param>
        /// <param name="IncludeLocations">Specify the output field to store the point used to calculate the distance</param>
        /// <param name="IndexKey"></param>
        /// <param name="options">The options for the aggregation. This is not required.</param>
        /// <typeparam name="T">The type of entity</typeparam>
        public virtual IAggregateFluent<T> GeoNear<T>(Coordinates2D NearCoordinates,
            Expression<Func<T, object>> DistanceField, bool Spherical = true, int? MaxDistance = null,
            int? MinDistance = null, int? Limit = null, BsonDocument Query = null, int? DistanceMultiplier = null,
            Expression<Func<T, object>> IncludeLocations = null, string IndexKey = null,
            AggregateOptions options = null) where T : IEntityBase
        {
            return DB.FluentGeoNear(NearCoordinates, DistanceField, Spherical, MaxDistance, MinDistance, Limit, Query,
                DistanceMultiplier, IncludeLocations, IndexKey, options, session);
        }

        /// <summary>
        /// Saves an entity partially with only the specified subset of properties.
        /// If Id value is null, a new entity is created. If Id has a value, then existing entity is updated.
        /// <para>TIP: The properties to be saved can be specified with a 'New' expression.
        /// You can only specify root level properties with the expression.</para>
        /// </summary>
        /// <typeparam name="T">Any class that implements IEntity</typeparam>
        /// <param name="entity">The entity to save</param>
        /// <param name="members">x => new { x.PropOne, x.PropTwo }</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<WriteResult> SaveOnlyAsync<T>(T entity, Expression<Func<T, object>> members,
            CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.SaveOnlyAsync(entity, members, this, cancellation);
        }

        /// <summary>
        /// Saves a batch of entities partially with only the specified subset of properties.
        /// If Id value is null, a new entity is created. If Id has a value, then existing entity is updated.
        /// <para>TIP: The properties to be saved can be specified with a 'New' expression.
        /// You can only specify root level properties with the expression.</para>
        /// </summary>
        /// <typeparam name="T">Any class that implements IEntity</typeparam>
        /// <param name="entities">The batch of entities to save</param>
        /// <param name="members">x => new { x.PropOne, x.PropTwo }</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<BulkWriteResult<T>> SaveOnlyAsync<T>(IEnumerable<T> entities,
            Expression<Func<T, object>> members, CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.SaveOnlyAsync(entities, members, this, cancellation);
        }

        /// <summary>
        /// Saves an entity partially excluding the specified subset of properties.
        /// If Id value is null, a new entity is created. If Id has a value, then existing entity is updated.
        /// <para>TIP: The properties to be excluded can be specified with a 'New' expression.
        /// You can only specify root level properties with the expression.</para>
        /// </summary>
        /// <typeparam name="T">Any class that implements IEntity</typeparam>
        /// <param name="entity">The entity to save</param>
        /// <param name="members">x => new { x.PropOne, x.PropTwo }</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<WriteResult> SaveExceptAsync<T>(T entity, Expression<Func<T, object>> members,
            CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.SaveExceptAsync(entity, members, this, cancellation);
        }

        /// <summary>
        /// Saves a batch of entities partially excluding the specified subset of properties.
        /// If Id value is null, a new entity is created. If Id has a value, then existing entity is updated.
        /// <para>TIP: The properties to be excluded can be specified with a 'New' expression.
        /// You can only specify root level properties with the expression.</para>
        /// </summary>
        /// <typeparam name="T">Any class that implements IEntity</typeparam>
        /// <param name="entities">The batch of entities to save</param>
        /// <param name="members">x => new { x.PropOne, x.PropTwo }</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<BulkWriteResult<T>> SaveExceptAsync<T>(IEnumerable<T> entities,
            Expression<Func<T, object>> members, CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.SaveExceptAsync(entities, members, this, cancellation);
        }

        /// <summary>
        /// Deletes a single entity from MongoDB in the transaction scope.
        /// <para>HINT: If this entity is referenced by one-to-many/many-to-many relationships, those references are also deleted.</para>
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        /// <param name="id">The Id of the entity to delete</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<long> DeleteAsync<T>(string id, CancellationToken cancellation = default)
            where T : IEntityBase
        {
            this.Detach(typeof(T), id);
            return DB.DeleteAsync<T>(id, this, cancellation);
        }

        protected internal virtual Task<long> DeleteTrackedAsync<T>(T entity, CancellationToken cancellation = default)
            where T : IEntityBase
        {
            if (entity is IRevisioned) return DeleteRevisionedAsync([entity], cancellation);
            this.Detach(entity);
            return DB.DeleteAsync<T>(entity.Id, this, cancellation);
        }

        private async Task<long> DeleteRevisionedAsync(IReadOnlyList<IEntityBase> targets, CancellationToken cancellation)
        {
            ThrowIfTransactionAborted();
            cancellation.ThrowIfCancellationRequested();
            if (!SupportTransaction)
                throw new InvalidOperationException("Deleting revisioned entities requires a MongoDB transaction.");
            var ownsTransaction = !Session.IsInTransaction;
            if (ownsTransaction) Session.StartTransaction();
            try
            {
                long count = 0;
                foreach (var entity in targets)
                {
                    var type = entity.GetType();
                    if (!ReferenceEquals(MemoryDataCache[type].GetValueOrDefault(entity.Id), entity)
                        || !DbDataCache[type].TryGetValue(entity.Id, out var original))
                        throw new InvalidOperationException($"Load {type.Name} [{entity.Id}] in this unit of work before deleting it.");
                    var snapshot = new TrackedSaveContext(entity, original);
                    count += await DB.DeleteDocumentsAsync(snapshot.Type.RootEntityType, [entity.Id], this, cancellation,
                        entity is IRevisioned ? snapshot : null);
                    if (entity is IRevisioned && !ownsTransaction) RememberUncommittedRevision(snapshot);
                    entity.DbContext = null;
                }
                if (ownsTransaction) await CommitMongoTransactionAsync(cancellation);
                return count;
            }
            catch
            {
                try { await AbortTransactionAsync(CancellationToken.None); }
                catch (Exception abortError) { Logger.LogError(abortError, "Failed to abort the delete transaction."); }
                throw;
            }
        }

        /// <summary>
        /// Bulk delete entities without any tracking
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="cancellation"></param>
        /// <returns></returns>
        public virtual Task<long> DeleteTypedAsync<T>(
            CancellationToken cancellation = default) where T : IEntityBase
        {
            return DB.DeleteTypedAsync<T>(this, cancellation);
        }

        /// <summary>
        /// Deletes multiple entities from MongoDB in the transaction scope
        /// <para>HINT: If these entities are referenced by one-to-many/many-to-many relationships, those references are also deleted.</para>
        /// <para>TIP: Try to keep the number of entities to delete under 100 in a single call</para>
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        /// <param name="entities">An IEnumerable of entities to delete</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<long> DeleteAsync<T>(IEnumerable<T> entities,
            CancellationToken cancellation = default) where T : IEntityBase
        {
            var targets = entities.ToArray();
            if (targets.Any(entity => entity is IRevisioned))
                return DeleteRevisionedAsync(targets.Cast<IEntityBase>()
                    .DistinctBy(entity => (DB.GetCacheInfo(entity.GetType()).RootEntityType, entity.Id)).ToArray(), cancellation);
            var entityIds = targets.Select(e => e.Id).ToList();
            this.Detach(typeof(T), entityIds);
            return DB.DeleteAsync<T>(entityIds, this, cancellation);
        }

        /// <summary>
        /// Deletes matching entities from MongoDB in the transaction scope
        /// <para>HINT: If these entities are referenced by one-to-many/many-to-many relationships, those references are also deleted.</para>
        /// <para>TIP: Try to keep the number of entities to delete under 100 in a single call</para>
        /// </summary>
        /// <typeparam name="T">The type of entity</typeparam>
        /// <param name="ids">An IEnumerable of entity Ids</param>
        /// <param name="cancellation">An optional cancellation token</param>
        public virtual Task<long> DeleteAsync<T>(IEnumerable<string> ids,
            CancellationToken cancellation = default) where T : IEntityBase
        {
            this.Detach(typeof(T), ids);
            return DB.DeleteAsync<T>(ids, this, cancellation);
        }

        /// <summary>
        /// Start a fluent aggregation pipeline with a $text stage with the supplied parameters in the transaction scope.
        /// <para>TIP: Make sure to define a text index with DB.Index&lt;T&gt;() before searching</para>
        /// </summary>
        /// <param name="findSearchType">The type of text matching to do</param>
        /// <param name="searchTerm">The search term</param>
        /// <param name="caseSensitive">Case sensitivity of the search (optional)</param>
        /// <param name="diacriticSensitive">Diacritic sensitivity of the search (optional)</param>
        /// <param name="language">The language for the search (optional)</param>
        /// <param name="options">Options for finding documents (not required)</param>
        public virtual IAggregateFluent<T> FluentTextSearch<T>(FindSearchType findSearchType, string searchTerm,
            bool caseSensitive = false, bool diacriticSensitive = false, string language = null,
            AggregateOptions options = null) where T : IEntityBase
        {
            return DB.FluentTextSearch<T>(findSearchType, searchTerm, caseSensitive, diacriticSensitive, language, options,
                session);
        }

        private static readonly MethodInfo SaveTrackedMethod = typeof(DB).GetMethod(nameof(DB.SaveTrackedAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
        private HashSet<IRevisioned>? _changedRevisions;
        private Dictionary<(Type Root, string Id), string?>? _uncommittedRevisions;

        // Saving replaces the snapshot and deleting removes it. Other sessions still see the first baseline.
        private void RememberUncommittedRevision(TrackedSaveContext write) =>
            (_uncommittedRevisions ??= new()).TryAdd((write.Type.RootEntityType, write.Entity.Id), write.ExpectedRevision);

        /// <summary>Inspect tracked fields and revision changes without querying the database or running save hooks.</summary>
        public TrackedRevision<T> GetTrackedRevision<T>(string id) where T : class, IRevisioned
        {
            ThrowIfTransactionAborted();
            var entity = MemoryDataCache.Get<T>(id);
            if (_uncommittedRevisions != null &&
                _uncommittedRevisions.TryGetValue((DB.GetCacheInfo(typeof(T)).RootEntityType, id), out var originalRevision))
                return new(entity, originalRevision, true);
            if (entity == null) return default;

            DbDataCache[typeof(T)].TryGetValue(id, out var original);
            var context = new TrackedSaveContext(entity, original);
            var changed = _changedRevisions?.Contains(entity) == true ||
                          context.CompareSnapshot(BsonDiffMode.Fast)?.AreEqual != true;
            return new(entity, context.ExpectedRevision, changed);
        }

        internal void MarkRevisionChanged(IRevisioned entity)
        {
            ThrowIfTransactionAborted();
            if (entity.Id == null || !MemoryDataCache[entity.GetType()].TryGetValue(entity.Id, out var tracked) || !ReferenceEquals(tracked, entity))
                throw new InvalidOperationException("The entity must be tracked by this unit of work.");
            (_changedRevisions ??= new(ReferenceEqualityComparer.Instance)).Add(entity);
        }

        internal virtual Task ProcessPendingChangesAsync(CancellationToken cancellation) => Task.CompletedTask;

        internal virtual Task ValidateTrackedEntitiesAsync(IEnumerable<IEntityBase> entities, CancellationToken cancellation)
            => Task.CompletedTask;

        internal virtual IQueryable<T> ExcludeDeferredDeletes<T>(IQueryable<T> query) where T : IEntityBase => query;
        internal virtual Task PersistDeferredDeletesAsync(CancellationToken cancellation) => Task.CompletedTask;

        private sealed record PreparedSave(
            Dictionary<Type, Dictionary<string, IEntityBase>> Groups,
            Dictionary<IEntityBase, TrackedSaveContext> Contexts)
        {
            internal IEnumerable<IEntityBase> Entities => Groups.Values.SelectMany(group => group.Values);
        }

        private async Task<Dictionary<IEntityBase, TrackedSaveContext>> RunTrackedSaveInterceptorsAsync(CancellationToken cancellation)
        {
            var contexts = new Dictionary<IEntityBase, TrackedSaveContext>(ReferenceEqualityComparer.Instance);
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                await ProcessPendingChangesAsync(cancellation);
                var pending = MemoryDataCache.TypedCacheDictionary.Values.SelectMany(group => group)
                    .Where(item => item.Value is (ISaveIntercepted or IRevisioned) && !contexts.ContainsKey(item.Value))
                    .ToArray();
                if (pending.Length == 0) return contexts;

                // Hooks may query inside the transaction. Plain validation must not start a snapshot.
                if (!IsInExplicitTransaction) TryEnsureTransaction();
                foreach (var (key, entity) in pending)
                {
                    var tracked = MemoryDataCache[entity.GetType()];
                    if (!ReferenceEquals(tracked.GetValueOrDefault(key), entity)) continue;
                    DbDataCache[entity.GetType()].TryGetValue(entity.Id, out var original);
                    var context = new TrackedSaveContext(entity, original);
                    if (!contexts.TryAdd(entity, context) || entity is not ISaveIntercepted intercepted) continue;
                    await intercepted.InterceptOnSave(original);
                    if (!ReferenceEquals(tracked.GetValueOrDefault(key), entity)) continue;
                    await intercepted.InterceptOnSave(original, context);
                }
            }
        }

        private async Task<PreparedSave> PrepareSaveChangesAsync(CancellationToken cancellation)
        {
            var contexts = await RunTrackedSaveInterceptorsAsync(cancellation);
            // Tracking keys can differ from the final ID, e.g. when assigning a fixed ID after Attach.
            var groups = MemoryDataCache.TypedCacheDictionary.Where(group => !group.Value.IsEmpty)
                .ToDictionary(group => group.Key, group => new Dictionary<string, IEntityBase>(group.Value));
            var save = new PreparedSave(groups, contexts);
            await ValidateTrackedEntitiesAsync(save.Entities, cancellation);
            EnsurePreparedGroups(groups);
            foreach (var entity in save.Entities)
            {
                if (entity is not (ISaveIntercepted or IRevisioned)) continue;
                if (!contexts.TryGetValue(entity, out var context))
                    throw new InvalidOperationException($"{entity.GetType().Name} [{entity.Id}] has no tracked save context.");
                if (!context.RequiresConditionalWrite) continue;
                context.PrepareWrite(entity is IRevisioned revisioned && _changedRevisions?.Contains(revisioned) == true);
                if (context.NeedsWrite && context.Type.RevisionElementName is { } revisionField)
                    RevisionSaveInterceptor.InterceptOnSave(context, revisionField, Session.IsInTransaction);
            }
            return save;
        }

        private void EnsurePreparedGroups(Dictionary<Type, Dictionary<string, IEntityBase>> groups)
        {
            foreach (var (root, tracked) in MemoryDataCache.TypedCacheDictionary)
            {
                var prepared = groups.GetValueOrDefault(root) ?? [];
                if (prepared.Any(item => !ReferenceEquals(tracked.GetValueOrDefault(item.Key), item.Value)))
                    throw new InvalidOperationException($"A tracked {root.Name} was detached or replaced after save preparation.");
                if (tracked.Count == prepared.Count) continue;

                // Validation queries may track additional documents, but cannot add work to this save.
                foreach (var (key, entity) in tracked)
                {
                    if (prepared.ContainsKey(key)) continue;
                    if (!DbDataCache[root].TryGetValue(entity.Id, out var original) ||
                        entity is IRevisioned revisioned && _changedRevisions?.Contains(revisioned) == true ||
                        !BsonDataDiffer.DiffEntity(DB.GetCacheInfo(entity.GetType()), original, entity).AreEqual)
                        throw new InvalidOperationException($"{entity.GetType().Name} [{entity.Id}] was added to the write set after save preparation.");
                }
            }
        }

        private async Task<MergedBulkWriteResult> WriteTrackedGroupsAsync(PreparedSave save,
            bool deferOrdinarySnapshots, CancellationToken cancellation)
        {
            var result = new MergedBulkWriteResult();
            // ConcurrentDictionary iteration varies across processes. Take shared write keys in a stable order.
            foreach (var (rootType, group) in save.Groups.OrderBy(pair => pair.Key.FullName, StringComparer.Ordinal))
            {
                var task = (Task<IBulkWriteResult>)SaveTrackedMethod.MakeGenericMethodFast(rootType)
                    .Invoke(null, [group.Values, save.Contexts, this, cancellation, deferOrdinarySnapshots])!;
                result += await task.ConfigureAwait(false);
            }
            return result;
        }

        private async Task<MergedBulkWriteResult> WriteOrdinaryWithRetryAsync(PreparedSave save, CancellationToken cancellation)
        {
            var inserts = save.Entities.Where(entity => entity.ModifiedOn == default).ToArray();
            for (var attempt = 1; ; attempt++)
            {
                MergedBulkWriteResult result;
                try
                {
                    result = await WriteTrackedGroupsAsync(save, true, cancellation);
                    await CommitMongoTransactionAsync(cancellation);
                }
                catch (MongoException ex) when (ex.HasErrorLabel("TransientTransactionError") && !ex.HasErrorLabel("UnknownTransactionCommitResult"))
                {
                    foreach (var entity in inserts) entity.ModifiedOn = default;
                    if (attempt >= 3) throw;
                    Logger.LogWarning(ex, "Retrying the tracked save in a new transaction after attempt {Attempt}.", attempt);
                    if (Session.IsInTransaction) await Session.AbortTransactionAsync(CancellationToken.None);
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), cancellation);
                    Session.StartTransaction();
                    continue;
                }

                foreach (var (rootType, groupResult) in result.Results)
                    if (groupResult.IsAcknowledged) UpdateDbDataCache(save.Groups[rootType].Values, rootType);
                await RunAfterCommitAsync();
                return result;
            }
        }

        internal virtual void RevisionWritten(IRevisioned entity) { }

        private async Task<MergedBulkWriteResult> PersistChangesAsync(PreparedSave save, CancellationToken cancellation)
        {
            var ownsTransaction = SupportTransaction && !Session.IsInTransaction && !IsInExplicitTransaction;
            if (ownsTransaction) Session.StartTransaction();
            EnlistSaveCallbacks();
            await PersistDeferredDeletesAsync(cancellation);
            if (ownsTransaction && save.Contexts.Count == 0 && PersistingTransaction == null)
                return await WriteOrdinaryWithRetryAsync(save, cancellation);

            // pims 支付保留：PersistingTransaction 预留写入在跟踪写入与提交之前执行（支付退款预留占额语义）。
            if (PersistingTransaction != null)
                foreach (Func<CancellationToken, Task> callback in PersistingTransaction.GetInvocationList())
                    await callback(cancellation);
            var result = await WriteTrackedGroupsAsync(save, false, cancellation);
            foreach (var write in save.Contexts.Values)
            {
                if (!write.NeedsWrite || write.Entity is not IRevisioned entity) continue;
                RevisionWritten(entity);
                if (IsInExplicitTransaction) RememberUncommittedRevision(write);
            }
            _changedRevisions?.Clear();
            if (Session.IsInTransaction && !IsInExplicitTransaction)
                await CommitTransactionAsync(cancellation).ConfigureAwait(false);
            else if (!SupportTransaction && !Session.IsInTransaction)
                await RunAfterCommitAsync().ConfigureAwait(false);
            return result;
        }

        /// <summary>
        /// Save changed entities to database, if an entity is not changed, it will not be saved.
        /// </summary>
        /// <param name="cancellation">An optional cancellation token</param>
        /// <returns>A list of saved entity ids in format of {entityType}@{entityId}</returns>
        public virtual async Task<MergedBulkWriteResult> SaveChanges(CancellationToken cancellation = default)
        {
            ThrowIfTransactionAborted();
            if (!EntityTrackingEnabled)
            {
                this.Logger.LogError("EntityTrackingEnabled is false, SaveChanges will not save any entities.");
                return default;
            }

            if (this.PreSaveChanges != default)
            {
                foreach (Func<Task> callback in this.PreSaveChanges.GetInvocationList())
                {
                    await callback();
                }
            }
            MergedBulkWriteResult result;
            PreparedSave? save = null;
            try
            {
                save = await PrepareSaveChangesAsync(cancellation);
                result = await PersistChangesAsync(save, cancellation);
            }
            catch (Exception ex)
            {
                if (ex is OptimisticConcurrencyException conflict)
                {
                    Logger.LogError("Optimistic concurrency conflict: {EntityType}[{EntityId}], fields: {ConflictingFields}",
                        conflict.EntityType?.Name, conflict.EntityId, string.Join(", ", conflict.ConflictingFields?.Select(f => f.FieldName) ?? []));
                    if (!Session.IsInTransaction) throw;
                }
                else Logger.LogError(ex, "Error saving changes.");
                try { await AbortTransactionAsync(CancellationToken.None); }
                catch (Exception abortError) { Logger.LogError(abortError, "Failed to abort the save transaction."); }
                if (save != null && ex is MongoException error && !error.HasErrorLabel("UnknownTransactionCommitResult"))
                {
                    // Earlier hooks can detach or replace an instance before the write set is final.
                    var batches = from entity in save.Entities
                                  let resolve = save.Contexts.GetValueOrDefault(entity)?.ResolveWriteError
                                  where resolve != null
                                  group entity by resolve;
                    foreach (var batch in batches)
                        if (await batch.Key(batch, error, cancellation) is { } rejection)
                            throw rejection;
                }
                throw;
            }

            if (this.PostSaveChanges != default)
            {
                foreach (Func<Task> callback in this.PostSaveChanges.GetInvocationList())
                {
                    await callback();
                }
            }
            return result;
        }

        #region IDisposable Support

        private bool disposedValue;

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    MemoryDataCache.TypedCacheDictionary.Clear();
                    DbDataCache.TypedCacheDictionary.Clear();
                    if (IsInExplicitTransaction)
                    {
                        this.Logger.LogWarning("Explicit transaction is not committed, aborted with disposing.");
                    }
                    try
                    {
                        if (session.IsInTransaction) session.AbortTransaction();
                    }
                    finally
                    {
                        // A request may leave without ever calling SaveChanges. Keep the synchronous
                        // IDisposable contract usable under a caller's synchronization context.
                        try
                        {
                            if (_abandoned is { Count: > 0 })
                                Task.Run(ReleaseAbandonedAsync).GetAwaiter().GetResult();
                        }
                        finally { session.Dispose(); }
                    }
                }

                disposedValue = true;
            }
        }

        public void Dispose()
        {
            Dispose(true);
        }

        #endregion

        public static ClientSessionOptions DefaultSessionOptions = new ClientSessionOptions
        {
            CausalConsistency = true,
            DefaultTransactionOptions = new TransactionOptions(
                            readPreference: ReadPreference.Primary,
                            readConcern: ReadConcern.Local,
                            writeConcern: WriteConcern.Acknowledged,
                            maxCommitTime: new Optional<TimeSpan?>(TimeSpan.FromSeconds(600))),
        };

        public void InsertOne<T>(T entity,
            InsertOneOptions? options = default, CancellationToken cancellationToken = default) where T : IEntityBase
        {
            this.Collection<T>().InsertOne(this.Session, entity, options, cancellationToken);
        }
        public void InsertMany<T>(IEnumerable<T> entities,
            InsertManyOptions? options = default, CancellationToken cancellationToken = default) where T : IEntityBase
        {
            this.Collection<T>().InsertMany(this.Session, entities, options, cancellationToken);
        }
        public Task InsertOneAsync<T>(T entity,
            InsertOneOptions? options = default, CancellationToken cancellationToken = default) where T : IEntityBase
        {
            return this.Collection<T>().InsertOneAsync(this.Session, entity, options, cancellationToken);
        }
        public Task InsertManyAsync<T>(IEnumerable<T> entities,
            InsertManyOptions? options = default, CancellationToken cancellationToken = default) where T : IEntityBase
        {
            return this.Collection<T>().InsertManyAsync(this.Session, entities, options, cancellationToken);
        }

        public virtual event Func<Task>? PreSaveChanges;
        public virtual event Func<Task>? PostSaveChanges;

        /// <inheritdoc />
        public override string ToString()
        {
            return $"{this.GetHashCode()}:{this.session?.GetHashCode()}";
        }

        internal void ThrowIfCancellationNotSupported(CancellationToken cancellation = default)
        {
            if (cancellation != default && this?.Session == null)
                throw new NotSupportedException("Cancellation is only supported within transactions for delete operations!");
        }

        private void UpdateDbDataCacheItem(IEntityBase dbEntity, Type rootType)
        {
            var bson = dbEntity.ToBson(rootType);
            var deserializedEntity = (IEntityBase)BsonSerializer.Deserialize(bson, rootType);
            this.DbDataCache[rootType][deserializedEntity.Id] = deserializedEntity;
        }

        public void UpdateDbDataCache<T>(T dbEntity) where T : IEntityBase
        {
            var cache = DB.GetCacheInfo(typeof(T));
            UpdateDbDataCacheItem(dbEntity, cache.RootEntityType);
        }

        public void UpdateDbDataCache<T>(IEnumerable<T> dbEntities) where T : IEntityBase
        {
            var cache = DB.GetCacheInfo(typeof(T));
            foreach (var dbEntity in dbEntities)
            {
                UpdateDbDataCacheItem(dbEntity, cache.RootEntityType);
            }
        }

        private void UpdateDbDataCache(IEnumerable<IEntityBase> dbEntities, Type rootType)
        {
            foreach (var dbEntity in dbEntities)
            {
                UpdateDbDataCacheItem(dbEntity, rootType);
            }
        }

        /// <summary>
        /// 取消特定对象的对象跟踪,
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="entity"></param>
        public void Detach<T>(T entity) where T : IEntityBase
        {
            ArgumentNullException.ThrowIfNull(entity);
            var entityType = entity.GetType();
            entity.DbContext = null;
            var entityId = entity.Id;
            this.Detach(entityType, entityId);
        }

        /// <summary>
        /// 取消特定对象的对象跟踪,
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="entity"></param>
        public void Detach(Type entityType, params IEnumerable<string> ids)
        {
            ArgumentNullException.ThrowIfNull(ids);
            var rootType = entityType.GetRootBsonClassMap().ClassType;
            foreach (var id in ids)
            {
                if (this.MemoryDataCache[rootType].TryRemove(id, out var detached) && detached is IRevisioned revisioned)
                    _changedRevisions?.Remove(revisioned);
                this.DbDataCache[rootType].TryRemove(id, out _);
            }
        }

        /// <summary>
        /// 取消特定对象的对象跟踪,
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="entities"></param>
        public void Detach<T>(params IEnumerable<T> entities) where T : IEntityBase
        {
            ArgumentNullException.ThrowIfNull(entities);
            foreach (var entity in entities.ToArray()) Detach(entity);
        }

        /// <summary>
        /// Join the current transaction or start one for the next SaveChanges.
        /// An explicit transaction keeps its owner. Returns false when transactions are unsupported.
        /// </summary>
        public bool TryEnsureTransaction()
        {
            ThrowIfTransactionAborted();
            if (!SupportTransaction) return false;
            if (!Session.IsInTransaction) Session.StartTransaction();
            return true;
        }

        /// <summary>
        /// 显式开启事务
        /// 显式开启的事务需要手动显式提交(或在Dispose的时候被回滚)
        /// </summary>
        public virtual IAsyncDisposable StartExplicitTransaction()
        {
            if (!SupportTransaction || Session.IsInTransaction)
                return new AsyncDisposable(() => ValueTask.CompletedTask);

            Session.StartTransaction();
            IsInExplicitTransaction = true;
            var owner = ++_explicitTransactionNumber;
            return new AsyncDisposable(async () =>
            {
                if (owner == _explicitTransactionNumber && IsInExplicitTransaction && Session.IsInTransaction)
                    await AbortTransactionAsync();
            });
        }

        private long _explicitTransactionNumber;

        /// <summary>
        /// 是否开启显式事务
        /// </summary>
        public bool IsInExplicitTransaction { get; protected set; }

        /// <summary>
        /// 显式提交事务, 配合StartExplicitTransaction使用
        /// </summary>
        /// <returns></returns>
        public virtual async Task CommitExplicitTransaction()
        {
            if (IsInExplicitTransaction) await CommitTransactionAsync();
            else Logger.LogWarning("Explicit transaction is not started, nothing will be committed.");
        }
    }
}
