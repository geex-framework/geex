using System;

namespace Geex.Gql.Attributes
{
    /// <summary>
    /// 声明计算属性在 getter 中间接依赖的 Lazy 导航属性名。
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><description>前端只查计算字段（如 <c>childCount</c>）、未直接查 Lazy 导航（如 <c>childNodes</c>）时，<c>AutoBatchLoad</c> 仍会为其预配 BatchLoad，避免 N+1。参见 <c>BatchLoadTestEntity</c>。</description></item>
    /// <item><description>可引用已通过 <c>ConfigLazyQuery</c> 注册的内部导航. 当计算属性返回该导航的实体类型时, 子字段沿同一导航继续批量加载.</description></item>
    /// <item><description>手动 <c>.BatchLoad()</c> 不受本特性影响；<c>AutoBatchLoad</c> 关闭时无运行时效果。</description></item>
    /// </list>
    /// </remarks>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = true)]
    public sealed class AutoBatchLoadDependsOnAttribute : Attribute
    {
        public AutoBatchLoadDependsOnAttribute(string navigationPropertyName)
        {
            NavigationPropertyName = navigationPropertyName;
        }

        public string NavigationPropertyName { get; }
    }
}
