using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

using MongoDB.Bson.Serialization;
using MongoDB.Entities.Core.Comparers;
using MongoDB.Entities.Interceptors;

namespace MongoDB.Entities.Utilities
{
    public class CachedDbContextQueryable<T, TSelect> : IOrderedQueryable<TSelect> where T : IEntityBase
    {
        private readonly DbContext _dbContext;
        private readonly Type _selectType = typeof(TSelect);
        private readonly Type _sourceType = typeof(T);
        private readonly Type _rootType;
        private readonly bool _skipBatchLoad;

        public Type ElementType => _selectType;
        public Expression Expression { get; }
        IQueryProvider IQueryable.Provider => TypedProvider;
        public IQueryProvider InnerProvider { get; }

        public CachedDbContextQueryProvider<T> TypedProvider { get; }

        public CachedDbContextQueryable(IQueryProvider provider, Expression expression)
            : this(provider, expression, false) { }

        internal CachedDbContextQueryable(IQueryProvider provider, Expression expression, bool skipBatchLoad)
        {
            _skipBatchLoad = skipBatchLoad;
            this.TypedProvider = provider as CachedDbContextQueryProvider<T>;
            this.InnerProvider = TypedProvider.InnerProvider;
            var visitor = new StandardizeQueryExpressionVisitor();
            this.Expression = visitor.Visit(expression);
            this._dbContext = TypedProvider.DbContext;
            this._rootType = _sourceType.GetRootBsonClassMap().ClassType;
        }

        public IEnumerator<TSelect> GetEnumerator()
        {
            var expression = this.Expression;
            if (QueryWindow.FromEmptySource(expression) is { } empty)
                return empty.Provider.CreateQuery<TSelect>(empty.Expression).GetEnumerator();

            if (_dbContext == null)
            {
                return this.InnerProvider.CreateQuery<TSelect>(expression).GetEnumerator();
            }

            if (!this.TypedProvider.EntityTrackingEnabled)
            {
                if (!_skipBatchLoad && TypedProvider.ProjectBatch(expression) is IQueryable<TSelect> projection)
                    return PostFilter(projection).GetEnumerator();

                var resultQuery = this.InnerProvider.CreateQuery<TSelect>(expression);

                if (_selectType.IsAssignableFrom(_sourceType) || _sourceType.IsAssignableFrom(_selectType))
                {
                    var entities = _selectType == _sourceType ? (IQueryable<T>)resultQuery : resultQuery.OfType<T>();
                    var attachedEntities = _dbContext.AttachNoTracking(entities).AsQueryable();
                    RunBatchLoad(attachedEntities);
                    var finalResult = _selectType == _sourceType ? (IQueryable<TSelect>)attachedEntities : attachedEntities.OfType<TSelect>();
                    finalResult = PostFilter(finalResult);
                    return finalResult.GetEnumerator();
                }
                else
                {
                    var result = resultQuery.AsQueryable();
                    result = PostFilter(result);
                    return result.GetEnumerator();
                }
            }
            else
            {
                var visitor = expression.ExtractQueryParts<T, TSelect>();
                // 对于GroupBy查询，直接执行原生查询
                if (visitor.IsGroupBySelectPattern)
                {
                    return this.InnerProvider.CreateQuery<TSelect>(expression).GetEnumerator();
                }
                var source = visitor.PreSelectExpression;
                var tracked = _dbContext.MemoryDataCache[_rootType];
                // Resolve identity after the database has evaluated mapped fields on unchanged rows.
                var snapshots = _dbContext.DbDataCache[_rootType];
                var overrides = tracked.Values.OfType<T>().Where(row =>
                    !snapshots.TryGetValue(row.Id, out var original) ||
                    !BsonDataDiffer.DiffEntity(DB.GetCacheInfo(row.GetType()), original, row).AreEqual).ToArray();
                List<T> page;
                if (overrides.Length == 0)
                {
                    page = InnerProvider.CreateQuery<T>(source).ToList();
                }
                else
                {
                    var ids = overrides.Select(row => row.Id).ToHashSet();
                    var (prefix, limit) = QueryWindow.BeforeMerge(source);
                    var persisted = InnerProvider.CreateQuery<T>(prefix).Where(row => !ids.Contains(row.Id));
                    if (limit.HasValue) persisted = persisted.Take(limit.Value);

                    var local = overrides.AsQueryable();
                    var matches = local.Provider.CreateQuery<T>(prefix.ReplaceSource(local, ReplaceType.OriginSource));
                    var candidates = matches.AsEnumerable().Concat(persisted.ToList()).AsQueryable();
                    var merged = QueryWindow.ForLocalMerge(source, prefix).ReplaceSource(candidates, ReplaceType.OriginSource);
                    page = candidates.Provider.CreateQuery<T>(merged).ToList();
                }

                _dbContext.UpdateDbDataCache(page.Where(row => !tracked.ContainsKey(row.Id)));
                var entities = _dbContext.Attach(page).AsQueryable();
                RunBatchLoad(entities);

                if (visitor.PostSelectExpression != null)
                {
                    var input = CachedDbContextQueryProvider<T>.ResumeSource(source, entities);
                    var postSelectExpression = visitor.PostSelectExpression.ReplaceSource(input, ReplaceType.SelectSource);
                    var finalResult = entities.Provider.CreateQuery<TSelect>(postSelectExpression);
                    finalResult = PostFilter(finalResult);
                    return finalResult.GetEnumerator();
                }
                else if (visitor.ExecuteExpression != null)
                {
                    var result = entities.Provider.Execute<IEnumerable<TSelect>>(
                        visitor.ExecuteExpression.ReplaceSource(entities, ReplaceType.OriginSource));
                    result = PostFilter(result.AsQueryable());
                    return result.GetEnumerator();
                }
                else
                {
                    var finalResult = _selectType == _sourceType ? (IQueryable<TSelect>)entities : entities.Cast<TSelect>().AsQueryable();
                    finalResult = PostFilter(finalResult);
                    return finalResult.GetEnumerator();
                }
            }
        }

        private IQueryable<TSelect> PostFilter(IQueryable<TSelect> result)
        {
            if (_dbContext?.DataFilters.IsEmpty == false)
            {
                foreach (var (targetType, value) in _dbContext.DataFilters)
                {
                    if (targetType.IsAssignableFrom(_sourceType))
                    {
                        if (typeof(ExpressionDataFilter<>).MakeGenericTypeFast(targetType)
                                .GetProperty(nameof(ExpressionDataFilter<T>.PostFilterExpression))
                                ?.GetValue(value) is LambdaExpression originExpression)
                        {
                            var lambda = originExpression.CastParamType<TSelect>();
                            result = result.Where((Expression<Func<TSelect, bool>>)lambda);
                        }
                    }
                }
            }

            return result;
        }

        private void RunBatchLoad(IQueryable entities)
        {
            if (!_skipBatchLoad) entities.BatchLoadLazyQueries(TypedProvider.BatchLoadConfig, TypedProvider.EntityTrackingEnabled);
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}
