# 导航与批量加载

## 写出等价的单条条件与批量条件

先检查同版本 `ConfigLazyQuery` 的重载和本模块的实体映射. 下例是同一集合中的父子关系. 子记录的 `ParentId` 指向父记录的 `Id`. 批量条件用同一组父键取出候选, 单条条件决定每个父对象应看到哪些记录.

```csharp
using System.Linq;
using Geex.Gql.Attributes;
using Geex.Storage;
using MongoDB.Entities;

namespace DirectoryExample;

public class Folder : Entity<Folder>
{
    public Folder()
    {
        ConfigLazyQuery(
            x => x.Children,
            child => child.ParentId == Id,
            parents => child => parents.Select(p => p.Id).ToList().Contains(child.ParentId));
    }

    public string ParentId { get; set; } = "";
    public IQueryable<Folder> Children => LazyQuery(() => Children);

    [AutoBatchLoadDependsOn(nameof(Children))]
    public int ChildCount => Children.Count();
}
```

如果另有业务筛选, 两种加载路径应返回相同的有效子集. 对非全局唯一的键, 还应匹配相应归属. 多个构造函数要走到注册导航的初始化代码, 特别核对数据库反序列化出来的实例. 单值导航按目标版本已有的 `Lazy<T>` 形式处理空值和缺失外键.

## 选择加载位置

- **手工查询**. 有明确消费方时按项目支持的 `query.BatchLoad(x => x.Children)` 等接口, 在物化前指定导航. 检查后续投影/分页是否仍使用带加载配置的查询. 批量条件需要能被目标数据库提供程序翻译.
- **GraphQL 选择集**. 检查 `GeexCoreModuleOptions.AutoBatchLoad`/`AutoBatchLoadTypeInterceptor` 及操作字段配置. 在提供 `UseAutoBatchLoad` 的版本中, 它作用于 Query/Mutation/Subscription 操作类型或其字段. 当只请求计算属性也要加载导航时, 用 `AutoBatchLoadDependsOn` 声明实际依赖的 CLR 成员名. 如果项目未引用对应特性, 查其既有批量加载入口.
- 当手工和自动加载都存在时, 对照实际命令次数选择负责该导航的层. 仅凭 GraphQL 返回值无法判断是否发生 N+1.

## 复现和验收

准备三个父对象, 分别关联 0/1/多条不同的子记录. 先按外键直接查询得到各组预期 ID, 再比较单条/批量/仅选择计算属性/选择嵌套字段的结果. 切换页码并用新作用域复跑, 区分缓存命中和真实批量加载. 通过项目已有的查询日志或隔离测试计数, 比较父对象数量增长时同一层关联的数据库调用次数.

当页面显示空值或少行时, 先对比原始 `items`/`totalCount` 和 `errors[].path`. 父行存在但导航为 `null`/空集合, 父行因非空字段错误变成 `null`, 以及客户端过滤了空行, 各自需要核对外键与可见范围/Schema 可空性与解析错误/客户端映射.

如果只在接口导航上返回空集合, 比较具体类和接口的查询根/映射/跟踪状态. 检查当前版本 `EmitPipelineStageForOfType` 等转换逻辑和实际发出的过滤条件. 当接口名被用作 `_t` 判别值时, 对照真实存储的类型标记. 同时覆盖确实需要限定派生类的情况, 避免放宽合法的派生类型过滤. 对照 GraphQL 实际字段名/片段与对象类型映射, 分清数据库未返回和响应未包含.
