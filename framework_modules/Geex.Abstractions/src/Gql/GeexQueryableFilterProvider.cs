using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

using Geex.Gql.AutoBatchLoad;

using HotChocolate;
using HotChocolate.Data;
using HotChocolate.Data.Filters;
using HotChocolate.Data.Filters.Expressions;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Types;

using Microsoft.Extensions.DependencyInjection;

using MongoDB.Entities.Utilities;

namespace Geex.Gql;

internal sealed class GeexQueryableFilterProvider() : QueryableFilterProvider(x => x.AddDefaultFieldHandlers())
{
    public override FieldMiddleware CreateExecutor<T>(string argumentName)
    {
        var filter = base.CreateExecutor<T>(argumentName);
        return next => filter(async context =>
        {
            await next(context).ConfigureAwait(false);
            if (context.Result == null ||
                (context.LocalContextData.TryGetValue(SkipFilteringKey, out var skip) && skip is true) ||
                context.Selection.Field.Arguments[argumentName].Type is not IFilterInputType type ||
                !type.ContextData.ContainsKey(GeexFilterFieldExtensions.PostFilterProperty))
            {
                return;
            }

            var node = context.LocalContextData.TryGetValue(ContextValueNodeKey, out var raw) && raw is IValueNode value
                ? value
                : context.ArgumentLiteral<IValueNode>(argumentName);
            if (PostFilterPlan.Create(type, node) is not { } plan)
            {
                return;
            }

            var visit = (VisitFilterArgument)context.Selection.Field.ContextData[ContextVisitFilterArgumentKey]!;
            var result = context.Result;
            var source = result switch
            {
                QueryableExecutable<T> executable => executable.Source,
                IEnumerable<T> items => items.AsQueryable(),
                _ => throw new GraphQLException("PostFilter requires a queryable or enumerable result.")
            };
            var query = Predicate<T>(visit, type, plan.Database, IsInMemoryQuery<T>(result));
            var post = Predicate<T>(visit, type, plan.InMemory, true);
            if (query != null) source = source.Where(query);
            if (post != null)
            {
                source = ApplyPostFilter(context, source, plan, post);
            }

            context.LocalContextData = context.LocalContextData.SetItem(SkipFilteringKey, true);
            context.Result = result is QueryableExecutable<T> wrapped ? wrapped.WithSource(source) : source;
        });
    }

    private static Expression<Func<T, bool>>? Predicate<T>(
        VisitFilterArgument visit, IFilterInputType type, IValueNode? node, bool inMemory)
    {
        if (node == null) return null;
        var visitor = visit(node, type, inMemory);
        if (visitor.Errors.Count != 0) throw new GraphQLException(visitor.Errors);
        visitor.TryCreateLambda(out Expression<Func<T, bool>>? predicate);
        return predicate;
    }

    private static IQueryable<T> ApplyPostFilter<T>(IMiddlewareContext context, IQueryable<T> source,
        PostFilterPlan plan, Expression<Func<T, bool>> predicate)
    {
        var limit = context.Services.GetService<GeexCoreModuleOptions>()?.MaxPostFilterCandidates
            ?? GeexCoreModuleOptions.DefaultMaxPostFilterCandidates;
        if (limit is <= 0 or int.MaxValue)
        {
            throw new InvalidOperationException("MaxPostFilterCandidates must be between 1 and 2147483646.");
        }

        context.RequestAborted.ThrowIfCancellationRequested();
        var candidates = source.Take(limit + 1);
        var rows = candidates.ToArray();
        if (rows.Length > limit)
        {
            throw new GraphQLException(ErrorBuilder.New()
                .SetCode("POST_FILTER_LIMIT_EXCEEDED")
                .SetMessage("PostFilter 候选记录超过 {0} 条, 请先缩小筛选范围.", limit)
                .SetExtension("limit", limit)
                .Build());
        }

        context.RequestAborted.ThrowIfCancellationRequested();
        if (candidates.Provider is ICachedDbContextQueryProvider provider)
        {
            provider.LoadPostFilterDependencies(rows, plan.Properties);
        }

        // 分页和 totalCount 共用一次计算结果.
        return rows.Where(predicate.Compile()).ToArray().AsQueryable();
    }
}
