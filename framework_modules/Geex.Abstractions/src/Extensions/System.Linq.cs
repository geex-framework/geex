using System.Collections;
using System.Collections.Generic;
using Geex;
using MongoDB.Entities;

// ReSharper disable once CheckNamespace
namespace System.Linq
{
    public static class LinqExtension
    {
        public static string FindCommonPrefix(this string str, params string[] more)
        {
            var prefixLength = str
                              .TakeWhile((c, i) => more.All(s => i < s.Length && s[i] == c))
                              .Count();

            return str[..prefixLength];
        }
        //public static List<TSource> ToList<TSource>(this IQueryable<TSource> source)
        //{
        //    if (source == null)
        //        throw new ArgumentNullException(nameof(source));
        //    return !(source is IIListProvider<TSource> ilistProvider) ? new List<TSource>(source) : ilistProvider.ToList();
        //}

        //public static IEnumerable<TResult> Cast<TEnum, TResult>(this IEnumerable<TEnum> source) where TEnum : Enumeration<TEnum, TResult> where TResult : IEquatable<TResult>, IComparable<TResult>
        //{
        //    if (source is IEnumerable<TResult> results)
        //        return results;
        //    if (source == null)
        //        throw new ArgumentNullException("source");
        //    return source.Select(x => (TResult)x);
        //}

        public static IEnumerable<TResult> CastEntity<TResult>(this IEnumerable source) where TResult : IEntityBase
        {
            if (source is IEnumerable<TResult> results)
                return results;

            ArgumentNullException.ThrowIfNull(source);

            // 检查源集合的元素类型是否实现了 IEntityBase
            var sourceType = source.GetType();
            if (sourceType.IsGenericType)
            {
                var elementType = sourceType.GetGenericArguments()[0];
                if (typeof(IEntityBase).IsAssignableFrom(elementType))
                {
                    return source.Cast<IEntityBase>().Select(x => x.CastEntity<TResult>());
                }
            }

            return source.Cast<TResult>();
        }

        public static T? GetById<T>(this IQueryable<T> query, string id) where T : IEntityBase
        {
            return query.FirstOrDefault(x => x.Id == id);
        }

        public static IQueryable<T> FilterByIds<T>(this IQueryable<T> query, params string[] ids) where T : class, IHasId
        {
            return query.Where(x => ids.Contains(x.Id));
        }
    }
}
