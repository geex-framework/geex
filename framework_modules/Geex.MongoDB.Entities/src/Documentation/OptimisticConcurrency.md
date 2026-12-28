# 跟踪实体的并发写入

`IUnitOfWork.SaveChanges()` 和底层的 `DbContext.SaveChanges()` 使用工作单元中首次读取的实体快照. 按实体需要选择字段合并或整条记录的版本校验.

## 普通实体

保存时比较快照与本地实体的持久化字段. 如果数据库中的 `ModifiedOn` 更新, 框架比较数据库和本地各自改动的字段. 不同字段可合并. 同一字段有不同改动时抛出 `OptimisticConcurrencyException`, 其中的 `ConflictingFields` 包含字段名及其原值/本地值/数据库值.

跟踪保存通过 `DbContext.Collection<T>()` 为每个根类型选择集合, 同一组的并发读取和写入使用该集合. 已加载的基类实体通过 `CastEntity<TChild>()` 转换后保留原始快照. 条件更新也校验原 BSON 类型, 在同一条更新中写入新类型和业务字段.

当 `SaveChanges()` 自行开启事务, 只保存普通实体且没有 `PersistingTransaction` 回调时, 写入或提交遇到明确的 `TransientTransactionError` 会在新事务中重试整次保存, 总计最多三次. `PreSaveChanges` 在这组尝试前执行一次. 提交成功后更新快照并执行 `AfterCommit` 回调. 提交结果未知时仅重试提交. 对显式或已开启的事务, 以及参与实体保存钩子或版本校验的工作单元, 调用方应在失败后按业务语义重新建立工作单元.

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
    public string Revision { get; set; } = "";
    public string Assignee { get; set; } = "";
    public string Status { get; set; } = "Pending";
}
```

- 在工作单元中创建并保存实体时, 框架生成首个版本. 更新已有实体时, 应先在同一工作单元中查询它.
- `IRevisioned` 只声明版本属性. 跟踪保存在调用实体的业务钩子前记录快照中的旧版本. 所有业务钩子执行完并确认需要更新已有记录后, `RevisionSaveInterceptor` 通过 `AddUpdateFilter` 将旧版本与业务条件组合. 业务字段/新版本/`ModifiedOn` 在同一条更新中写入. 无持久化改动时保留当前版本. 同一工作单元再次保存时使用上次成功写入的快照.
- 实体自身的持久化字段变化由 `SaveChanges()` 自动检测并推进版本. 如果一次领域操作只修改了关联记录或产生了日志/事件, 且要求该实体的旧版本也失效, 在领域方法中对已跟踪的实体调用 `entity.MarkRevisionChanged()`. 同一实体重复标记只推进一次, 新版本在实际写入时生成.
- 版本缺失/为 null/为空字符串的历史数据在第一次实际更新时获得版本. 并发更新中只有一个能取得该版本. 已被删除的记录在更新时也产生冲突.
- 工作单元写入版本实体需要 MongoDB 副本集或分片集群的事务支持. 版本过期和条件更新产生的 MongoDB 写冲突 112 都抛出 `RevisionConflictException`. 异常包含实体类型/ID/期望版本, 驱动错误保留为内部异常. 事务回滚后, 调用方应在新工作单元中重新读取并判断是否继续操作.

版本校验覆盖跟踪保存时的新增和更新. `SaveOnlyAsync`/`SaveExceptAsync`/`DB.SaveAsync`/原生 MongoDB 写入和删除按各自的 API 语义执行. 对版本敏感的业务写入应统一使用跟踪保存. 跨 HTTP 请求判断用户看到的数据是否已过期, 需要由业务接口传递用户读取时的版本.
