# 权限定义与字段绑定

## 从宿主确认生效方式

从入口模块沿依赖找到 `AuthorizationModule` 或宿主替换的实现. 在使用 Geex Casbin 扩展的项目中, 查 `AddCasbinAuthorization`/`CasbinAuthorizationPolicyProvider`/`CasbinAuthorizationHandler` 和 `AuthorizationTypeInterceptor`. 先确认运行宿主加载的程序集, 再查当前版本的 `AppPermission.DynamicValues` 及授权管理入口是否能列出目标键.

- **最终键值**. 常见的 `AppPermission<T>` 单参数构造路径采用 `模块_对象_字段`. 例如 `inventory_query_stockItem` 的 `Mod`/`Obj`/`Field` 为 `inventory`/`query`/`stockItem`. 检查继承链中已拼接的前缀. 使用静态属性公开权限, 按项目的 `PermissionStringAnalyzer` 和运行时解析共同支持的格式命名. 三段各用字母数字可避免额外下划线造成的拆分歧义.
- **显式策略**. 传入 `.Authorize(permission)` 的是该动作的策略. `.Authorize()` 使用宿主的默认策略. 在默认只要求登录的宿主, 仍需核对动作权限在哪一层检查. 单一字符串策略和角色集合是不同重载. 多个入口共用一项业务权限时以显式映射为准.
- **隐式字段授权**. 有些版本将权限按 `Obj` 分组, 用运行时类型的驼峰名与 Schema 字段名匹配 `Field`, 再插入授权中间件. 改名/接口类型/自定义字段名时检查实际匹配及执行结果. Schema 文本里没有 `@authorize` 仍可能经过中间件. 核对是否已有显式和隐式检查叠加.
- **匹配范围**. 追到当前版本的 `CasbinRequirement` 和 Casbin 匹配模型 (v11 的 `CasbinPolicyCache`). v11 内置的 GraphQL Casbin 处理器按对象/字段构造要求, 传入的模块为 `*`. 仅改变模块前缀不能隔离同名动作. 当两个模块的对象和字段同名时, 分别用仅有其中一项授权的身份验证. 以目标宿主的实测决定是否需要调整键或策略.

在提供策略失效通知的 v11 宿主中, 以两个独立缓存核对直接授权/角色启停/成员增减. 区分事务内读取和其他实例提交后读取. 验证回滚不会发布, 并在丢失通知时核对实际授权结果和双向成员列表. 业务写入使用工作单元的提交回调. 外部导入完成后, 需要主动重读本机策略时调用 `IRbacEnforcer.Reload()`.

## 显式绑定示例

下例适用于提供 `QueryExtension<T>` 的版本. `IStockReader` 由宿主按请求范围提供, `VisibleItems()` 已按该请求的有效数据范围筛选. 点击查看库存时要求相应的查询权限, 只能在可见集合内按 ID 查找.

```csharp
using System.Linq;
using Geex;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Inventory;

public class InventoryPermission : AppPermission<InventoryPermission>
{
    public InventoryPermission(string value) : base($"inventory_{value}") { }

    public static InventoryPermission Read { get; } = new("query_stockItem");
}

public record StockRow(string Id, string Name);

public interface IStockReader
{
    IQueryable<StockRow> VisibleItems();
}

public sealed class StockQuery(IStockReader reader) : QueryExtension<StockQuery>
{
    protected override void Configure(IObjectTypeDescriptor<StockQuery> descriptor)
    {
        descriptor.BindFieldsExplicitly();
        descriptor.Field(x => x.StockItem(default!)).Authorize(InventoryPermission.Read);
        base.Configure(descriptor);
    }

    public StockRow? StockItem(string id) =>
        reader.VisibleItems().FirstOrDefault(row => row.Id == id);
}
```

在这个示例中, 有权查询但不在可见集合中的记录返回 `null`. 如果目标项目规定返回明确的业务错误, 应遵循该项目的契约. 写操作还要按当前状态和请求作用域校验目标, 用新请求回读实际结果.

## 其他入口

在 MVC/最小 API/后台作业中核对当前资源类型和服务层已有策略. 例如依赖 `IMiddlewareContext` 的 GraphQL 授权处理器有特定的调用上下文. 项目若通过 `CheckSubjectPermissionRequest` 或 `IRbacEnforcer.EnforceAsync(subject, permission)` 在业务层判断, 沿用该入口并核对实际主体和拒绝结果. 复用同一业务的策略定义时分别验证每条调用路径.
