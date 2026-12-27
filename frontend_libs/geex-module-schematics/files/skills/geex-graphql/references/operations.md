# 根扩展与操作示例

## 查询与分页

使用 `Geex.Gql.Types` 的版本通常由扩展基类的 `Configure` 设置根名称, 覆盖后保留 `base.Configure(descriptor)`. 如框架通过 `TryAddGeexAssembly` 扫描导出类型, 检查扩展为公开的具体类型且所属程序集已被装配. 下面的 `IProductReader` 由宿主在请求作用域提供, 返回当前调用者可见的查询. 项目已有授权键时沿用对应字段策略.

```csharp
using System.Linq;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace ProductSearch;

public record ProductRow(string Id, string Name);

public interface IProductReader
{
    IQueryable<ProductRow> VisibleProducts();
}

public sealed class ProductQuery(IProductReader reader) : QueryExtension<ProductQuery>
{
    protected override void Configure(IObjectTypeDescriptor<ProductQuery> descriptor)
    {
        descriptor.BindFieldsExplicitly();
        descriptor.Field(x => x.Products())
            .Authorize()
            .UseOffsetPaging<ObjectType<ProductRow>>()
            .UseFiltering<ProductRow>()
            .UseSorting<ProductRow>();
        base.Configure(descriptor);
    }

    public IQueryable<ProductRow> Products() => reader.VisibleProducts();
}
```

如果宿主使用 `InterfaceType<T>` 或自己的对象类型, 应选择对应的分页节点类型并核对具体实现. 需要限制筛选字段的项目沿用 `BindFieldsExplicitly` 和已有字段映射. 遵循当前中间件顺序, 不要在相同查询上叠加手动 `Skip/Take`. 当 Schema 提供 `skip`/`take`/`items`/`totalCount` 时, 客户端操作可以写成下面的形式.

```graphql
query ProductPage($skip: Int!, $take: Int!) {
  products(skip: $skip, take: $take) {
    items { id name }
    totalCount
  }
}
```

`totalCount` 取决于宿主的分页配置. 当宿主注册 `GeexFilterConvention` 和 `GeexSortConvention` 时, 核对 `filter`/`sort` 和 `ascend`/`descend`. 其他宿主可能用 `where`/`order` 等名称, 以实际 Schema 为准. 若输出含计算或导航属性, 核对 `UseFiltering`/`UseSorting` 显式绑定的可查询字段. 对 `IQueryable` 核对提供程序收到的筛选/排序/分页和总数查询. 使用游标连接时按实际的 `edges`/`nodes`/`pageInfo` 和游标翻页. 选两页不重叠的数据, 核对稳定排序下的首尾 ID 及筛选后总数.

### v11 的关联条件和计算属性

先核对宿主 Schema. 按办理人或参与关系查流程时, 分别传 `approvalFlow` 的 `request.activeAuditUserId` 或 `request.stakeholderUserId`. 管理端按收件人查询时使用 `messages(toUserId: $userId)`. 把关联条件应用到有权限的数据范围后再计数和分页. 分别核对当前步骤/后续步骤/多重关系和不可见目标.

可翻译的计算属性按需在筛选和排序中分别声明 `Field`. 核对 `GEEX012` 提示的属性链. 对需要本地求值且候选集有界的筛选使用 `PostFilterField`. 排序使用可翻译的键. 对可空字段分别准备缺失/显式空值/有效值, 比较数据库命中 ID 与按 getter 求值的结果. 单独查询 `totalCount` 并复查分页.

## 变更与订阅

在支持代管的设置模块中, 宿主保留登录上下文, 查询 `settings(request: { tenantCode: $code })`. 编辑携带目标 `writeTarget` 的作用域/键/版本. 恢复继承时传同一编码与 `restoreRevision`. 冲突刷新后核对目标层和新版本.


- 变更从 `MutationExtension<T>` 的字段配置追到请求处理器或领域服务. 区分 GraphQL 输入省略/显式 `null`/默认值. 对同步错误/业务拒绝分别查 `data` 和 `errors[].extensions`. HTTP 成功码不能单独证明写入成功. 对照宿主事务处理器确认保存时点.
- 订阅在提供 `SubscriptionExtension<T>` 和 `[SubscribeAndResolve]` 的版本中可通过 `ITopicEventReceiver` 接收异步流. 对照发布者的主题/载荷/订阅者范围和生效时点. 确认异步枚举传递取消令牌, 订阅关闭时释放流. 有些协议会先发就绪事件, 需用实际业务标识核实后续事件.
- 实测先建立订阅并确认就绪, 再触发一次业务动作. 核对目标订阅收到的载荷与重查结果, 取消后核对连接释放. 只在 Schema 看见字段不足以说明传输已接通.

<a id="offline"></a>
## 离线检查

从装有 Node.js 和 `graphql` 的客户端包目录运行. 将 `$skill` 指向当前技能目录, 将例中的文件名换成实际输入. 多份 SDL 放在 `--` 前, 操作和用到的片段放在后面.

```powershell
node "$skill/scripts/check-operations.cjs" ./schema.graphql ./client-extensions.gql -- ./products.gql ./fields.gql
```

工具只读取显式列出的本地 UTF-8 文件. SDL 应能组成一份有效的 Schema. 工具按 GraphQL 标准规则整体校验操作和片段, 会报告重复名称或未使用的片段. 选择同一次生成涉及的文档, 不混用不同宿主. 成功返回 0, 输入或校验失败返回非零. 工具不连接 API, 不提取 TypeScript 模板, 不解释 Codegen 插件/自定义转换. 需要这些能力时使用原项目的生成流程.
