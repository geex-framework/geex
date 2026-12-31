# 跟踪实体的并发写入

`IUnitOfWork.SaveChanges()` 和底层的 `DbContext.SaveChanges()` 使用工作单元中首次读取的实体快照. 按实体需要选择字段合并或整条记录的版本校验.

## 保存顺序

一次跟踪保存分为准备和持久化两个阶段.

1. 准备期间, Geex 工作单元先发布已排队的领域事件, 再按注册顺序执行一次 `PreSaveChanges`. 此后每轮先处理队列中的领域事件, 再处理尚未拦截的跟踪实例. 当事件队列为空且没有待拦截的实例时, 工作单元确定本次保存的实体集合.
2. Geex 工作单元对集合中的每个 `IEntity` 异步执行一次 `Validate(cancellation)`. 全部校验通过后, 框架按最终状态准备条件写入. 事件处理器新增的 `IRevisioned` 同样获得首个版本, 事件处理器加载并修改的版本实体同样检查旧版本.
3. 持久化期间, 工作单元执行延迟删除, 再按已确定的集合写入. 无事务环境下, 版本写入所需的事务检查先于延迟删除.

不同进程可能以不同次序遍历跟踪缓存. 当多个事务需要写入相同的键时, 交叉占用可能让两笔事务都回滚. 持久化阶段按根实体类型全名的序号顺序处理各组. 每组先执行普通批量写入, 再按实体 ID 的序号顺序逐条执行条件写入. 业务上互斥的新建操作仍应有共同的唯一键. 例如创建租户时, 编码检查和内置角色初始化使用同一事务快照, 并发创建由唯一索引裁决. 若写入发生冲突或重复键错误, 则工作单元尝试回滚后再按批查询主库核实重码. 参见[跟踪保存回归](../../test/TestRevisionedSave.cs).

例如, A 的保存钩子发布事件, 处理器挂接 B, B 的钩子又发布事件修改 A. 本次保存只调用一次 A 的各个钩子, 并用修改后的 A 校验和计算差异. 同一 ID 的替换实例独立参与拦截.

校验可以查询其他记录. 若在确定集合后新增待写入的实体, 或分离/替换集合中的实例, 则工作单元应抛出 `InvalidOperationException`.

## 保存扩展迁移

Geex 11 移除了 `DbContext.PersistingTransaction`. 升级时移除该事件的订阅, 按业务目的迁移回调并重新编译调用方.

如果项目重写了 Geex 11 候选版的 `DbContext.BeforeTrackedWritesAsync`, 升级时移除该重写. 在 `PreSaveChanges` 中准备业务变更, 在实体的 `Validate(cancellation)` 中校验最终状态.

| 业务目的 | 推荐入口 |
| --- | --- |
| 校验最终状态 | 在实体的 `Validate(cancellation)` 中只读检查. 例如 [User](../../../Geex.Extensions.Identity/src/Core/Entities/User.cs) 仅在新建时复查同租户其他账号的手机号. |
| 解释并发写入失败 | 当保存前校验无法判断竞争结果时, 可在 `ISaveIntercepted.InterceptOnSave` 中设置 `TrackedSaveContext.ResolveWriteError`. 持久化失败后, 框架先尝试回滚, 再按回调分组核对. 每个回调接收本次登记它且最终参与保存的实体集合/原始 MongoDB 异常/取消令牌. 同一批记录需要一起核对时, 将同一静态方法赋给各记录的回调. 若提交结果未知, 则跳过核对. 若无法确认业务原因, 则回调应返回 `null`. 同一回调至多执行一次. 框架收到首个非空异常后即结束核对, 全部返回 `null` 时保留原错误. [租户创建](../../../Geex.Extensions.MultiTenant/src/Core/Entities/Tenant.cs)在同一等待时限内核对全部新增编码, 仅在主库已有其他租户占用编码时报告重码. |
| 同步关联数据 | 在实体方法/保存拦截/领域事件处理器中使用同一工作单元跟踪新增和删除. 需要一起成功时, 在登记领域事件时设置 `work.DbContext.RequireDomainEventSuccess = true`. 该工作单元需要事务支持, 领域事件失败会阻止保存. |
| 与下一次保存配套的暂存资源 | `EnlistResource(key, committed, abandoned)` 在最外层提交成功后执行 `committed`. 当工作单元最终回滚或未经确认提交就释放时, 工作单元应执行一次 `abandoned`. 内部写入重试保留登记. 若提交结果未知, 则资源所有者应在清理前用独立读回确认归属. |
| 保存成功后刷新缓存 | 使用 `AfterSave(key, action)` 关联下一次保存. 若动作直接属于已开启的事务, 则使用 `AfterCommit(key, action)`. 显式事务内的多次保存共用外层提交时点. |
| 回滚时丢弃模块内待处理状态 | 订阅 `TransactionAborted`. 工作单元通过 `AbortTransactionAsync` 完成回滚时通知订阅者. 普通持久化内部的中间重试不会触发此通知. |

[角色与权限](../../../Geex.Extensions.Authorization/src/Core/Casbin/RbacEnforcer.cs) 按规则类型和授权对象合并本批次的变更, 在领域事件中比较已有规则和期望规则. 工作单元只新增缺少的规则并删除失效的规则. 未变化的记录保留原 ID, 存量数据无需批量迁移. 替换整组直接授权时, `IRbacEnforcer` 标记目标用户或角色的版本变化. 同时替换互不重叠的规则也会触发版本检查. 角色详情和复制优先读取当前工作单元的待保存规则. 未修改时通过当前 MongoDB 会话读取直接授权. 权限缓存随保存登记, 在事务提交后刷新. 回滚时丢弃待处理的变更.

当租户权限上限调整导致直接授权变化时, 授权模块应在同一事务中推进相关角色或用户的版本. 授权模块无跟踪读取用户 ID, 合并当前工作单元内的用户归属, 再按直接授权差异分批加载需要修改的用户. 仅通过角色继承权限的用户保留原版本.

当多个[组织](../../../Geex.Extensions.Identity/src/Core/Entities/Org.cs)在同一次保存中复用已释放的编码时, 组织模块应在事务内按原 ID/版本和旧索引键释放被复用的索引项. 最终条件写入恢复 `CodeScope` 并保存新编码. 组织改码无需调整框架按 ID 写入的顺序.

## 普通实体

保存时比较快照与本地实体的持久化字段. 如果数据库中的 `ModifiedOn` 更新, 框架比较数据库和本地各自改动的字段. 不同字段可合并. 同一字段有不同改动时抛出 `OptimisticConcurrencyException`, 其中的 `ConflictingFields` 包含字段名及其原值/本地值/数据库值.

在同一上下文中, LINQ 查询/`Find`/跟踪保存/按条件删除都通过 `DbContext.Collection<T>()` 选择集合. 当上下文自定义路由时, 条件删除应在目标集合内选取 ID 并删除匹配记录. 参见[集合路由回归](../../test/TestTrackedCollectionRouting.cs).

已加载的基类实体通过 `CastEntity<TChild>()` 转换后保留原始快照. 条件更新也校验原 BSON 类型, 在同一条更新中写入新类型和业务字段.

当持久化阶段自行开启事务且本次保存没有实体保存拦截或版本控制时, 写入或提交遇到明确的 `TransientTransactionError` 会在新事务中重试持久化, 总计最多三次. 各次尝试共用准备阶段确定的集合, 领域事件/`PreSaveChanges`/校验都只处理一次. 提交成功后更新快照并执行 `AfterCommit` 回调. 提交结果未知时仅重试提交. 对显式事务/准备期间已开启的事务/涉及保存拦截或版本校验的工作单元, 调用方应在失败后按业务语义重新建立工作单元.

## 给跟踪更新追加条件

实体通过 `ISaveIntercepted` 实现自己的保存回调. `AddUpdateFilter<T>` 的类型化条件使用已映射的实体类, 驱动会将 CLR 属性翻译为 BSON 字段. 当 `T` 是接口时, 请传入使用存储字段名的 `BsonDocument`. 下面的双参数重载要求预约在数据库中的状态仍为 `Pending` 时才允许更新.

```csharp
public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
{
    context.AddUpdateFilter(Builders<Reservation>.Filter.Eq(x => x.Status, "Pending"));
    return Task.CompletedTask;
}
```

每次 `SaveChanges()` 都为参与拦截的实体创建独立上下文. 同一实体先执行原有单参数业务钩子, 再执行双参数钩子, 每个钩子最多执行一次. 如果某个钩子分离了实体, 该实例后续的钩子也会跳过. 所有业务钩子执行完后才计算字段差异, 因此一个钩子对其他跟踪实体的修改也参与本次保存. 业务代码应避免依赖不同实体的回调顺序.

有实际修改时, 框架将 ID 和本次追加的所有条件以 AND 合并到写入业务字段的同一条 MongoDB 更新, 并关闭 upsert. 普通实体继续按字段检查并发改动. 业务条件未命中会抛出带实体类型和 ID 的 `OptimisticConcurrencyException`. 仅追加条件不会触发写入. 有条件的新实体使用插入, ID 已存在时返回驱动的重复键错误.

`SaveOnlyAsync`/`SaveExceptAsync` 的单条和批量调用以及 `DB.SaveAsync` 继续使用原有单参数业务钩子. 双参数钩子只参与跟踪保存.

## 需要整体一致的实体

在实体上通过公开的字符串属性 `Revision` 实现 `MongoDB.Entities.IRevisioned`, 并将该属性映射为 BSON 字符串. 可以通过 `BsonElement` 自定义存储字段名. 映射缺失时跟踪保存会报告具体实体类型.

```csharp
public class Reservation : EntityBase<Reservation>, IRevisioned
{
    public string Revision { get; set => field = value ?? ""; } = "";
    public string Assignee { get; set; } = "";
    public string Status { get; set; } = "Pending";
}
```

- 在工作单元中创建并保存实体时, 框架生成首个版本. 更新已有实体时, 应先在同一工作单元中查询它.
- `IRevisioned` 只声明版本属性. 跟踪保存在调用实体的业务钩子前记录快照中的旧版本. 所有业务钩子执行完并确认需要更新已有记录后, `RevisionSaveInterceptor` 通过 `AddUpdateFilter` 将旧版本与业务条件组合. 业务字段/新版本/`ModifiedOn` 在同一条更新中写入. 无持久化改动时保留当前版本. 同一工作单元再次保存时使用上次成功写入的快照.
- 实体自身的持久化字段变化由 `SaveChanges()` 自动检测并推进版本. 如果一次领域操作只修改了关联记录或产生了日志/事件, 且要求该实体的旧版本也失效, 在领域方法中对已跟踪的实体调用 `entity.MarkRevisionChanged()`. 同一实体重复标记只推进一次, 新版本在实际写入时生成.
- 若历史版本缺失/为 BSON null/为空字符串, 则实体应统一读出空字符串. 属性初值处理缺字段, setter 处理显式 null. 客户端应按原值传回空字符串. 若受保护的操作缺少版本或传入 null, 则服务端应拒绝请求.
- 版本缺失/为 null/为空字符串的历史数据在第一次实际更新时获得版本. 并发更新中只有一个能取得该版本. 已被删除的记录在更新时也产生冲突.
- 工作单元写入版本实体需要 MongoDB 副本集或分片集群的事务支持. 版本过期和条件更新产生的 MongoDB 写冲突 112 都抛出 `RevisionConflictException`. 异常包含实体类型/ID/期望版本, 驱动错误保留为内部异常. 事务回滚后, 调用方应在新工作单元中重新读取并判断是否继续操作.

条件写入触发 `MongoWriteException` 时, 调用方可通过 `error.GetTrackedEntityType()` 获取目标实体类型, 配合驱动的 `WriteError.Category` 和 `Details` 判断重复键. 无跟踪信息时返回 `null`.

版本校验覆盖跟踪保存时的新增/更新及跟踪实体的删除. 当删除已加载的 `IRevisioned` 时, 工作单元应以原始版本和 ID 共同限定目标. 若记录已变化或被删除, 则工作单元应报告 `RevisionConflictException` 并回滚当前事务. 修改内存中的 `Revision` 无法改变已读取的快照. 跟踪删除与保存使用相同的 `DbContext.Collection<T>()`, 包含自定义集合和派生实体的根集合.

迁移时先在当前工作单元加载实体, 保持事务支持, 再调用实体的 `DeleteAsync()`. 使用 Geex 工作单元按 ID 删除时, 工作单元先加载目标再执行实体删除. 原始 `DB.DeleteAsync`/底层 `DbContext` 按 ID 的无跟踪删除/`SaveOnlyAsync`/`SaveExceptAsync`/`DB.SaveAsync`/原生 MongoDB 写入按各自的 API 语义执行. 对版本敏感的业务写入应统一使用跟踪实体. 跨 HTTP 请求判断用户看到的数据是否已过期, 需要由业务接口传递用户读取时的版本.

当调用 `uow.DeleteAsync<T>(ids)` 时, 工作单元应在删除前按当前可见范围复核已跟踪的存量目标. 若任一目标已不存在或不可见, 则工作单元应拒绝整批请求. 一次按 ID 删除多条已保存记录需要事务支持. 重复 ID 只计一次, 保存前丢弃的新实体不计入存量记录数.

跨工作单元操作前, 可通过 `dbContext.GetTrackedRevision<Reservation>(id)` 检查当前工作单元中的版本实体. 该方法只检查本地跟踪数据, 不查询数据库或执行保存钩子.

- `Entity` 是当前跟踪的实例, 未跟踪时为空. 在删除版本实体后到事务提交前, `Entity` 为空, `HasUncommittedChanges` 为 `true`, `OriginalRevision` 保留首次写入前的版本.
- `HasUncommittedChanges` 覆盖缺少原始快照的跟踪实例/持久化字段差异/`MarkRevisionChanged()` 标记及显式事务中已保存但尚未提交的版本写入.
- `OriginalRevision` 是本地变更依据的版本. 显式事务多次保存同一记录时, 该值保留首次写入前的版本, 直到外层提交. 若要与其他工作单元核对, 请使用同一记录的已提交版本.
