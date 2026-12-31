using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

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
            return (IQueryable)InvokeTyped(CreateTypedQuery, ElementType(expression), expression)!;
        }

        private static Type ElementType(Expression expression) =>
            expression.Type.GetInterfaces().Prepend(expression.Type)
                .FirstOrDefault(type => type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(IQueryable<>))
                ?.GetGenericArguments()[0] ?? throw new ArgumentException("Expected a queryable expression.", nameof(expression));

        internal static IQueryable ResumeSource(Expression expression, IQueryable<T> rows)
        {
            var type = ElementType(expression);
            return type.IsAssignableFrom(typeof(T)) ? rows : rows.OfType(type);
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

            if (expression is MethodCallExpression scalar && StandardizeQueryExpressionVisitor.HasExplicitDefault(scalar))
            {
                // Only real matches go through attachment and batch loading. The caller owns the fallback.
                var matches = CreateQuery<TResult>(scalar.Arguments[0]).ToList().AsQueryable();
                return matches.Provider.Execute<TResult>(scalar.ReplaceSource(matches, ReplaceType.DirectSource));
            }

            if (DbContext == null) return InnerProvider.Execute<TResult>(expression);
            if (BatchLoadConfig.SubBatchLoadConfigs.Count != 0)
                expression = QueryWindow.PrepareTerminal(expression);

            if (!EntityTrackingEnabled)
            {
                if (expression is MethodCallExpression terminal && terminal.Method.DeclaringType == typeof(Queryable) &&
                    ProjectBatch(terminal.Arguments[0]) is { } projection)
                {
                    var arguments = terminal.Arguments.Skip(1).Prepend(projection.Expression);
                    return projection.Provider.Execute<TResult>(terminal.Update(null, arguments));
                }

                var result = InnerProvider.Execute<TResult>(expression);
                if (result is T entity)
                {
                    var attached = DbContext.AttachNoTracking(entity);
                    if (BatchLoadConfig.SubBatchLoadConfigs.Count != 0)
                        new[] { attached }.AsQueryable().BatchLoadLazyQueries(BatchLoadConfig, false);
                    return (TResult)(object)attached;
                }
                return result;
            }

            var parts = expression.ExtractQueryParts<T, TResult>();
            if (parts.HasGroupBy)
            {
                var result = InnerProvider.Execute<TResult>(expression);
                return result is T entity ? (TResult)(object)DbContext.AttachNoTracking(entity) : result;
            }

            var terminalCall = parts.ExecuteExpression ?? throw new NotSupportedException();
            var projected = parts.PostSelectExpression != null;
            var countOnly = !projected && terminalCall is
                { Method.Name: Q.Count or Q.LongCount or Q.Any, Arguments.Count: 1 };
            // Enumeration owns tracking, post-filters and preloading. Resume at the first unexecuted stage.
            var rows = CreateQuery<T>(parts.PreSelectExpression, countOnly).ToList().AsQueryable();
            var operation = terminalCall.ReplaceSource(ResumeSource(parts.PreSelectExpression, rows), projected ? ReplaceType.SelectSource : ReplaceType.DirectSource);
            return rows.Provider.Execute<TResult>(operation);
        }
    }
}
