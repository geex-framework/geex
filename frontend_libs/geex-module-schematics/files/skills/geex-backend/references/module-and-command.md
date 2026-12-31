# 装配和命令示例

## 定位模块未生效的原因

1. 确认启动工程使用的入口模块. 在使用 `GeexEntryModule<T>` 的宿主中, 由入口沿 `[DependsOn(typeof(...))]` 找到应用模块和业务模块. 添加工程引用解决编译依赖, 启动依赖决定模块是否参与初始化. 已有模块内添加命令通常只需检查所在程序集.
2. 查所用版本的 `GeexModule<TModule>.ConfigureServices`. 采用程序集扫描的版本从 `typeof(TModule).Assembly` 注册 MediatX 处理器并调用 `TryAddGeexAssembly`. 覆盖该方法时保留基类调用. 当处理器和模块不在同一程序集时, 核对额外程序集如何参与注册. GraphQL 根扩展还要检查类型是否公开且可实例化.
3. 若模块继承 `GeexModule<TModule, TOptions>`, 检查 `TOptions` 的 `BindSection`/`Enabled` 和启动环境. 若覆盖方法在基类返回后仍自行注册服务, 应分别检查自定义注册与框架扫描. 对缺失的服务, 在请求作用域中核实构造依赖和生命周期.
4. 若请求未找到处理器, 对照调用处推断的请求/响应泛型实参和处理器接口, 包括实体与领域接口的差别. 例如 `IRequest<IItem>` 对应 `IRequestHandler<CreateItem, IItem>`. 当已有通用处理器时, 查其接口和默认实现后再决定是否覆盖.

升级带 Elasticsearch 日志的 v11 宿主时, 核对所有生效配置源. `Logging:Elasticsearch:AutoRegisterTemplate` 默认关闭. 当宿主负责维护模板时, 显式启用并验证首次批量提交的模板请求. 若模板由部署系统管理, 则显式关闭并核对批量写入. `TemplateName` 只指定名称.

## 示例模块

下例使用 C# 12 和提供 `GeexCoreModule` / `MediatX` 的版本. 示例展示已有业务入口完成权限及上下文检查后的命令. 将 `CatalogModule` 接入目标宿主实际使用的依赖链. 采用已有应用服务的项目可保留原入口.

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using Geex;
using Geex.Storage;
using MediatX;
using Volo.Abp.Modularity;

namespace Catalog;

[DependsOn(typeof(GeexCoreModule))]
public class CatalogModule : GeexModule<CatalogModule> { }

public sealed record CreateItem(string Name) : IRequest<Item>;

public class Item : Entity<Item>
{
    protected Item() { }

    public Item(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }

    public string Name { get; private set; } = "";
}

public sealed class CreateItemHandler(IUnitOfWork work) : IRequestHandler<CreateItem, Item>
{
    public Task<Item> Handle(CreateItem request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(work.Attach(new Item(request.Name)));
    }
}
```

调用方可以用 `await work.Request(new CreateItem(name), cancellationToken)` 获取已加入工作单元的实体. 由宿主或拥有工作单元的调用方按约定保存. 当调用方要求持久化成功时, 在提交完成后用返回的 ID 从新作用域读回. 空白名称应在挂接前失败.

## 项目使用生成的 Create 时

检查目标工程启用的 `Geex.Analyzer` 版本和生成的扩展方法. 实现为 `IUnitOfWorkCreateMethodGenerator` 的版本会从实体的公开构造函数中选取末参为 `IUnitOfWork` 的重载, 以其余参数生成 `work.Create(...)`. 该生成器负责构造对象, 还要检查构造函数或工厂何处调用 `Attach`. 保留已有创建路径, 避免重复挂接或跳过校验. 编译找不到扩展时按构造函数/分析器引用/生成文件及命名空间的顺序排查.
