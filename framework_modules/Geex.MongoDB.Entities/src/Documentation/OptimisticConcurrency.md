# 跟踪实体的并发写入

`IUnitOfWork.SaveChanges()` 和底层的 `DbContext.SaveChanges()` 使用工作单元中首次读取的实体快照. 按实体需要选择字段合并或整条记录的版本校验.

## 普通实体

保存时比较快照与本地实体的持久化字段. 如果数据库中的 `ModifiedOn` 更新, 框架比较数据库和本地各自改动的字段. 不同字段可合并. 同一字段有不同改动时抛出 `OptimisticConcurrencyException`, 其中的 `ConflictingFields` 包含字段名及其原值/本地值/数据库值.

## 给跟踪更新追加条件

实体通过 `ISaveIntercepted` 实现自己的保存回调. 下面的双参数重载要求预约在数据库中的状态仍为 `Pending` 时才允许更新.

```csharp
public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
{
    context.AddUpdateFilter(Builders<Reservation>.Filter.Eq(x => x.Status, "Pending"));
    return Task.CompletedTask;
}
```

每次 `SaveChanges()` 都为每个拦截实体创建独立上下文. 原有单参数业务钩子和新增的双参数钩子各执行一次. 所有钩子执行完后才计算字段差异. 有实际修改时, 框架将 ID 和本次追加的所有条件以 AND 合并到写入业务字段的同一条 MongoDB 更新, 并关闭 upsert. 普通实体继续按字段检查并发改动. 业务条件未命中会抛出带实体类型和 ID 的 `OptimisticConcurrencyException`. 仅追加条件不会触发写入. 有条件的新实体使用插入, ID 已存在时返回驱动的重复键错误.

`SaveOnlyAsync`/`SaveExceptAsync` 的单条和批量调用以及 `DB.SaveAsync` 继续使用原有单参数业务钩子. 双参数钩子只参与跟踪保存.

## 需要整体一致的实体

在实体上实现 `MongoDB.Entities.IRevisioned`, 将 `Revision` 映射为 BSON 字符串.

```csharp
public class Reservation : EntityBase<Reservation>, IRevisioned
{
    public string Revision { get; set; } = "";
    public string Assignee { get; set; } = "";
    public string Status { get; set; } = "Pending";
}
```

- 在工作单元中创建并保存实体时, 框架生成首个版本. 更新已有实体时, 应先在同一工作单元中查询它.
- `IRevisioned` 只声明版本属性. 跟踪保存将这类实体交给独立的 `RevisionSaveInterceptor`, 由它通过 `AddUpdateFilter` 追加快照旧版本. 同一实体实现 `ISaveIntercepted` 时, 它的业务钩子也可以准备字段或追加条件. 业务字段/新版本/`ModifiedOn` 在同一条更新中写入. 无持久化改动时保留当前版本. 同一工作单元再次保存时使用上次成功写入的快照.
- 版本缺失/为 null/为空字符串的历史数据在第一次实际更新时获得版本. 并发更新中只有一个能取得该版本. 已被删除的记录在更新时也产生冲突.
- 工作单元写入版本实体需要 MongoDB 副本集或分片集群的事务支持. 版本过期和条件更新产生的 MongoDB 写冲突 112 都抛出 `RevisionConflictException`. 异常包含实体类型/ID/期望版本, 驱动错误保留为内部异常. 事务回滚后, 调用方应在新工作单元中重新读取并判断是否继续操作.

版本校验覆盖跟踪保存时的新增和更新. `SaveOnlyAsync`/`SaveExceptAsync`/`DB.SaveAsync`/原生 MongoDB 写入和删除按各自的 API 语义执行. 对版本敏感的业务写入应统一使用跟踪保存. 跨 HTTP 请求判断用户看到的数据是否已过期, 需要由业务接口传递用户读取时的版本.
