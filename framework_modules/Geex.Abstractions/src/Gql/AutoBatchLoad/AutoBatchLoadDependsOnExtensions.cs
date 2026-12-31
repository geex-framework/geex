using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Geex.Gql.Attributes;

using HotChocolate.Types;

using MongoDB.Entities;
using MongoDB.Entities.Utilities;

namespace Geex.Gql.AutoBatchLoad
{
    internal static class AutoBatchLoadDependsOnExtensions
    {
        public static IReadOnlyList<string> GetAutoBatchLoadDependsOnNavigationNames(this PropertyInfo property) =>
            property.GetCustomAttributes<AutoBatchLoadDependsOnAttribute>()
                .Select(attribute => attribute.NavigationPropertyName)
                .Where(name => !string.IsNullOrEmpty(name))
                .Distinct()
                .ToArray();

        public static void LoadPostFilterDependencies<T>(
            this ICachedDbContextQueryProvider provider, T[] candidates, IReadOnlyCollection<PropertyInfo> properties)
        {
            // 即使只请求 totalCount, 也要从实际实现类型上读取导航依赖.
            foreach (var group in candidates.OfType<IEntityBase>().GroupBy(entity => entity.GetType()))
            {
                var pending = new BatchLoadConfig();
                var names = properties.SelectMany(property =>
                    OutputFieldExtensions.MapToEntityProperty(group.Key, property)
                        .GetAutoBatchLoadDependsOnNavigationNames()).Distinct();
                foreach (var name in names)
                {
                    if (provider.BatchLoadConfig.SubBatchLoadConfigs.Values.Any(node =>
                            node.Property.Name == name && node.AppliesTo(group.First())))
                    {
                        continue;
                    }

                    if (group.Key.ResolveBatchLoadProperty(name) is { } navigation)
                    {
                        pending.RegisterBatchLoad(navigation, group.Key);
                    }
                }

                group.AsQueryable().BatchLoadLazyQueries(pending, provider.EntityTrackingEnabled);
            }
        }
    }
}
