using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

using MongoDB.Bson.Serialization;
using MongoDB.Entities.Interceptors;
using MongoDB.Entities.Utilities;

namespace MongoDB.Entities.Utilities
{
    public interface ICachedDbContextQueryProvider : IQueryProvider
    {
        public DbContext DbContext { get; set; }
        public bool EntityTrackingEnabled { get; set; }
        public BatchLoadConfig BatchLoadConfig { get; }
    }
    internal interface INoTrackingQueryProvider
    {
        IQueryable<TElement> CreateNoTrackingQuery<TElement>(Expression expression);
    }

    public class CachedDbContextQueryProvider<T> : ICachedDbContextQueryProvider, INoTrackingQueryProvider where T : IEntityBase
    {
        public bool EntityTrackingEnabled { get; set; }
        public BatchLoadConfig BatchLoadConfig { get; } = new BatchLoadConfig();
        public DbContext DbContext { get; set; }
        public IQueryProvider InnerProvider { get; }

        internal static MethodInfo queryableWhereMethodInfo =
            typeof(Queryable).GetMethods().First(x => x.Name == nameof(Queryable.Where));

        public bool PreFiltered { get; private set; }

        public CachedDbContextQueryProvider(IQueryProvider innerProvider, DbContext dbContext)
        {
            this.InnerProvider = innerProvider;
            this.EntityTrackingEnabled = dbContext?.EntityTrackingEnabled ?? false;
            this.DbContext = dbContext;
        }

        IQueryable<TElement> INoTrackingQueryProvider.CreateNoTrackingQuery<TElement>(Expression expression)
        {
            // Sibling queries share this provider. Keep the applied filters and copy the navigation plan.
            var branch = new CachedDbContextQueryProvider<T>(InnerProvider, DbContext)
            {
                EntityTrackingEnabled = false,
                PreFiltered = this.PreFiltered
            };
            branch.BatchLoadConfig.ApplySelectionBatchLoad(BatchLoadConfig);
            return branch.CreateQuery<TElement>(expression);
        }

        private static readonly MethodInfo CreateTypedQuery = GenericMethod(nameof(CreateQuery));
        private static readonly MethodInfo ExecuteTypedQuery = GenericMethod(nameof(Execute));

        private static MethodInfo GenericMethod(string name) =>
            typeof(IQueryProvider).GetMethods().Single(method => method.Name == name && method.IsGenericMethodDefinition);

        public IQueryable CreateQuery(Expression expression)
        {
            ArgumentNullException.ThrowIfNull(expression);
            var sequence = expression.Type.GetInterfaces().Prepend(expression.Type)
                .FirstOrDefault(type => type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(IQueryable<>))
                ?? throw new ArgumentException("Expected a queryable expression.", nameof(expression));
            return (IQueryable)InvokeTyped(CreateTypedQuery, sequence.GetGenericArguments()[0], expression)!;
        }

        object? IQueryProvider.Execute(Expression expression)
        {
            ArgumentNullException.ThrowIfNull(expression);
            return InvokeTyped(ExecuteTypedQuery, expression.Type, expression);
        }

        private object? InvokeTyped(MethodInfo method, Type type, Expression expression) =>
            method.MakeGenericMethodFast(type).Invoke(this, BindingFlags.DoNotWrapExceptions, null, [expression], null);
        /// <summary>
        /// 用于添加前置过滤器
        /// </summary>
        /// <typeparam name="TElement"></typeparam>
        /// <param name="expression"></param>
        /// <returns></returns>
        public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
            => CreateQuery<TElement>(expression, false);

        private IQueryable<TElement> CreateQuery<TElement>(Expression expression, bool skipBatchLoad)
        {
            if (!this.PreFiltered)
            {
                if (DbContext?.DataFilters.Any() == true)
                {
                    foreach (var (targetType, value) in DbContext.DataFilters)
                    {
                        if (targetType.IsAssignableFrom(typeof(T)))
                        {
                            if (typeof(ExpressionDataFilter<>).MakeGenericTypeFast(targetType).GetProperty(nameof(ExpressionDataFilter<>.PreFilterExpression))?.GetValue(value) is LambdaExpression originExpression)
                            {
                                var lambda = originExpression.CastParamType<T>();
                                var methodInfo = queryableWhereMethodInfo.MakeGenericMethodFast(typeof(T));
                                expression = Expression.Call(null, methodInfo, expression, lambda);
                            }
                        }
                    }
                }

                this.PreFiltered = true;
            }
            return new CachedDbContextQueryable<T, TElement>(this, expression, skipBatchLoad);
        }

        internal IQueryable? ProjectBatch(Expression expression)
        {
            if (BatchLoadConfig.SubBatchLoadConfigs.Count == 0) return null;

            expression = QueryWindow.PushBeforeProjection(expression);
            MethodCallExpression? first = null;
            for (var stage = expression; stage is MethodCallExpression call && call.Method.DeclaringType == typeof(Queryable); stage = call.Arguments[0])
            {
                if (call.Method.Name == Q.GroupBy) return null;
                if (call.Method.Name is Q.Select or Q.SelectMany) first = call;
            }
            if (first == null) return null;

            var inputType = first.Method.GetGenericArguments()[0];
            var roots = InnerProvider.CreateQuery<T>(first.Arguments[0]);
            IQueryable entities = DbContext.AttachNoTracking(roots).AsQueryable();
            entities.BatchLoadLazyQueries(BatchLoadConfig, false);
            if (!inputType.IsAssignableFrom(typeof(T))) entities = entities.OfType(inputType);
            return entities.Provider.CreateQuery(expression.ReplaceSource(entities, ReplaceType.SelectSource));
        }

        public TResult Execute<TResult>(Expression expression)
        {
            if (QueryWindow.FromEmptySource(expression) is { } empty)
                return empty.Provider.Execute<TResult>(empty.Expression);

            expression = new StandardizeQueryExpressionVisitor().Visit(expression);
            //expression = ExpressionOptimizer.Visit(expression);
            //var sw = Stopwatch.StartNew();
            var sourceType = typeof(T);
            var resultType = typeof(TResult);
            var rootType = typeof(T).GetRootBsonClassMap().ClassType;
            //Debug.WriteLine($"CachedDbContextQueryableProvider.Execute {sourceType}=>{resultType} started.");
            try
            {
                if (this.DbContext != null)
                {
                    if (!this.EntityTrackingEnabled)
                    {
                        if (BatchLoadConfig.SubBatchLoadConfigs.Count != 0 &&
                            expression is MethodCallExpression terminal && terminal.Method.DeclaringType == typeof(Queryable))
                        {
                            // Only a trailing, row-preserving projection is irrelevant to cardinality.
                            while (terminal is { Method.Name: Q.Count or Q.LongCount or Q.Any,
                                       Arguments: [MethodCallExpression { Method.Name: Q.Select } select] } &&
                                   select.Method.DeclaringType == typeof(Queryable))
                            {
                                terminal = Expression.Call(typeof(Queryable), terminal.Method.Name,
                                    [select.Method.GetGenericArguments()[0]], select.Arguments[0]);
                            }

                            // The sequence element type may differ from the terminal result (e.g. Count or Any).
                            if (ProjectBatch(terminal.Arguments[0]) is { } projection)
                            {
                                var arguments = terminal.Arguments.Skip(1).Prepend(projection.Expression);
                                return projection.Provider.Execute<TResult>(terminal.Update(null, arguments));
                            }
                            expression = terminal;
                        }

                        var result = this.InnerProvider.Execute<TResult>(expression);
                        if (result is T entity)
                        {
                            entity = DbContext.AttachNoTracking(entity);
                            if (BatchLoadConfig.SubBatchLoadConfigs.Count != 0)
                                new[] { entity }.AsQueryable().BatchLoadLazyQueries(BatchLoadConfig, false);
                            result = (TResult)(object)entity;
                        }

                        //Debug.WriteLine($"CachedDbContextQueryableProvider.Execute {sourceType}=>{resultType} finished, within {sw.ElapsedMilliseconds}ms.");
                        return result;
                    }

                    if (expression is MethodCallExpression methodCallExpression)
                    {
                        TResult result;
                        var visitor = expression.ExtractQueryParts<T, TResult>();

                        // 对于GroupBy查询，直接通过内部提供者执行，因为缓存数据无法简单应用到分组查询
                        if (visitor.HasGroupBy)
                        {
                            result = this.InnerProvider.Execute<TResult>(expression);
                            if (resultType.IsAssignableFrom(sourceType) || sourceType.IsAssignableFrom(resultType))
                            {
                                result = (TResult)(object)DbContext.AttachNoTracking((T)(object)result);
                            }
                            return result;
                        }

                        var localEntities = this.DbContext.MemoryDataCache[rootType].Values.OfType<T>();
                        IQueryable<T> entities;
                        var skipBatchLoad = ShouldSkipBatchLoadOnExecute(expression, visitor);
                        var dbQuery = this.CreateQuery<T>(visitor.PreSelectExpression, skipBatchLoad);
                        if (localEntities.Any())
                        {
                            var dbEntities = dbQuery
                            //.Where(x => !localIds.Contains(x.Id))
                            .ToList();

                            if (dbEntities.Count != 0)
                            {
                                dbEntities = this.DbContext.Attach(dbEntities.Except(localEntities)).ToList();
                                this.DbContext.UpdateDbDataCache(dbEntities);
                            }

                            entities = localEntities.Union(dbEntities).AsQueryable();
                            var resultQueryExpression =
                                visitor.PreSelectExpression.ReplaceSource(entities, ReplaceType.OriginSource);
                            entities = entities.Provider.CreateQuery<T>(resultQueryExpression).AsQueryable();
                        }
                        else
                        {
                            var dbEntities = dbQuery.AsEnumerable();
                            dbEntities = this.DbContext.Attach(dbEntities.Except(localEntities));
                            this.DbContext.UpdateDbDataCache(dbEntities);
                            entities = dbEntities.AsQueryable();
                        }

                        if (!skipBatchLoad)
                        {
                            entities.BatchLoadLazyQueries(this.BatchLoadConfig);
                        }

                        if (visitor.PostSelectExpression != default)
                        {
                            if (!typeof(TResult).IsAssignableTo<T>())
                            {
                                return entities.Provider.Execute<TResult>(
                                    visitor.ExecuteExpression.ReplaceSource(entities, ReplaceType.OriginSource));
                            }
                            else
                            {
                                var selectResult = entities.Provider.CreateQuery<TResult>(
                                    visitor.PostSelectExpression.ReplaceSource(entities, ReplaceType.DirectSource));
                                if (visitor.ExecuteExpression != default)
                                {
                                    result = selectResult.Provider.Execute<TResult>(
                                        visitor.ExecuteExpression.ReplaceSource(selectResult, ReplaceType.DirectSource));
                                    //Debug.WriteLine($"CachedDbContextQueryableProvider.Execute {sourceType}=>{resultType} finished, within {sw.ElapsedMilliseconds}ms.");
                                    return result;
                                }
                            }

                        }

                        if (visitor.ExecuteExpression != default)
                        {
                            result = entities.Provider.Execute<TResult>(
                                visitor.ExecuteExpression.ReplaceSource(entities, ReplaceType.OriginSource));

                        }
                        else
                        {
                            result = (TResult)entities;
                        }

                        //Debug.WriteLine($"CachedDbContextQueryableProvider.Execute {sourceType}=>{resultType} finished, within {sw.ElapsedMilliseconds}ms.");
                        return result;
                    }

                    throw new NotSupportedException();
                }

                var otherResult = this.InnerProvider.Execute<TResult>(expression);
                //Debug.WriteLine($"CachedDbContextQueryableProvider.Execute {sourceType}=>{resultType} finished, within {sw.ElapsedMilliseconds}ms.");
                return otherResult;
            }
            finally
            {
                //if (sw.ElapsedMilliseconds > 200)
                //{
                //Debug.WriteLine($"CachedDbContextQueryableProvider.Execute {sourceType}=>{resultType} takes long, query: {expression}");
                //}
            }
        }

        private static bool ShouldSkipBatchLoadOnExecute<TResult>(
            Expression expression,
            QueryPartsExpressionVisitor<T, TResult> visitor)
        {
            if (IsScalarCountResult<TResult>())
            {
                return true;
            }

            if (ContainsCountMethod(expression))
            {
                return true;
            }

            if (visitor.ExecuteExpression != default && ContainsCountMethod(visitor.ExecuteExpression))
            {
                return true;
            }

            return false;
        }

        private static bool IsScalarCountResult<TResult>() =>
            typeof(TResult) == typeof(int) || typeof(TResult) == typeof(long);

        private static bool IsCountOnlyExecution<TResult>(Expression expression)
        {
            if (typeof(TResult) != typeof(int) && typeof(TResult) != typeof(long))
            {
                return false;
            }

            return ContainsCountMethod(expression);
        }

        private static bool ContainsCountMethod(Expression expression)
        {
            switch (expression)
            {
                case MethodCallExpression methodCall:
                    if (methodCall.Method.Name is nameof(Enumerable.Count) or nameof(Enumerable.LongCount) or nameof(Queryable.Count) or nameof(Queryable.LongCount))
                    {
                        return true;
                    }

                    return (methodCall.Object != null && ContainsCountMethod(methodCall.Object)) ||
                           methodCall.Arguments.Any(ContainsCountMethod);
                case UnaryExpression unary:
                    return ContainsCountMethod(unary.Operand);
                default:
                    return false;
            }
        }
    }
}
