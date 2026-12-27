# GraphQL 列表筛选

Geex v11 在 [GeexFilterConvention](../framework_modules/Geex.Abstractions/src/Gql/GeexFilterConvention.cs) 中使用 Hot Chocolate 的 `filter` 参数. Resolver 返回保留租户/组织/权限及业务条件的 `IQueryable<T>`. 在 `UseFiltering<T>` 中用 `BindFieldsExplicitly()` 声明允许查询的字段.

| 数据来源 | 在筛选输入中声明 | 示例 |
| --- | --- | --- |
| 存储字段 | `Field` | 流程 `status` |
| 数据库能计算的属性 | `Field` | 消息 `time` 映射到 `createdOn`, 支付 `remainingRefundableAmount` 按金额和状态计算 |
| 需要读取候选对象的属性 | `PostFilterField` | 流程 `canEdit`/`canEditForm`, 组织 `parentOrgCode` |
| 需要跨集合检索的大范围条件 | 在业务查询中按获准范围先解析关联 ID, 再组合查询 | 收件人/角色成员 |

## 在数据库里计算

业务规则只写在实体的只读 getter 中. [支付实体](../framework_modules/Geex.Extensions.Payments/src/Core/Entities/Payment.cs)根据支付状态和已占用金额计算可退余额.

```csharp
public decimal RemainingRefundableAmount => Status == PaymentStatusEnum.Succeeded
    ? Amount - RefundedAmount - ReservedRefundAmount : 0m;
```

[支付列表](../framework_modules/Geex.Extensions.Payments/src/Gql/PaymentQuery.cs)通过接口开放这个属性.

```csharp
.UseFiltering<IPayment>(fields =>
{
    fields.BindFieldsExplicitly();
    fields.Field(payment => payment.Status);
    fields.Field(payment => payment.RemainingRefundableAmount);
})
```

普通 LINQ 也可以直接使用 getter. 例如[支付超时任务](../framework_modules/Geex.Extensions.Payments/src/Core/Jobs/PaymentTimeoutJob.cs)复用实体判断交易是否仍在进行.

```csharp
var expired = discovery.Query<Payment>().Where(x => x.IsOpen && x.ExpireAt <= now);
```

[消息列表](../framework_modules/Geex.Extensions.Messaging/src/Gql/MessageQuery.cs)的 `Time => CreatedOn` 也按普通字段声明. 当属性已有 BSON 映射时, 数据库查询应优先读取存储字段. 在实体项目引用同版 `Geex.Analyzer` 并重新编译后, [Geex ORM](../framework_modules/Geex.MongoDB.Entities/README.md#computed-properties) 会展开支持的 getter. 查询翻译失败时会返回错误. 需要允许客户端按可翻译属性排序时, 在 `UseSorting<T>` 中单独使用 `Field` 声明.

例如 `bool Pending => FinishedAt == null` 中的 `FinishedAt` 是可空日期. 当旧文档缺少该字段或值为 BSON `null` 时, 按 `Pending` 筛选应同时命中这两类记录. `uint` 和 `uint?` 的整除保留 C# 的截断语义. 均使用 `Field`, [查询回归](../framework_modules/Geex.MongoDB.Entities/test/TestNullableArithmetic.cs)覆盖查询和计数.

## 处理 GEEX012

当筛选或排序 `Field` 直接引用无法展开的计算属性时, `Geex.Analyzer` 在使用处给出 Warning. 提示包含出错的属性链和原因. 例如 `fields.Field(flow => flow.CanEditForm)` 依赖当前用户. 确认候选集有界且属性可在本地求值后, 可选择 `PostFilterField` 修复. 修复器保留 `.Name(...)` 等链式配置, 并在需要时导入 `HotChocolate.Types`.

排序应使用可翻译的键. 若必须在内存排序, 先限定完整候选集, 排序后再分页. 排序字段和 [LINQ 查询](../framework_modules/Geex.MongoDB.Entities/README.md#query-diagnostics)只提示, 循环依赖需先修正 getter. 普通输出字段和已忽略的字段不触发此规则.

## 按办理人/参与人和收件人查询

把关联条件交给拥有业务语义的查询入口. 先限定可见记录, 在服务端对符合条件的记录计数和分页. 例如在装有审批和消息模块的宿主查询同一用户的两类记录.

```graphql
query RelatedItems($userId: String!, $skip: Int!, $take: Int!) {
  approvalFlow(request: { activeAuditUserId: $userId }, skip: $skip, take: $take) {
    totalCount
    items { id name }
  }
  messages(toUserId: $userId, skip: $skip, take: $take) {
    totalCount
    items { id }
  }
}
```

| 旧用法或场景 | v11 写法 |
| --- | --- |
| `activeNode.auditUserId` | `approvalFlow(request: { activeAuditUserId: $userId })` 只返回未归档的处理中流程, 见[当前办理人](../framework_modules/Geex.Extensions.ApprovalFlows/README.md#按用户筛选流程). |
| `stakeholders` | 传 `request.stakeholderUserId` 查任意参与关系. 同时传两个用户条件时取交集. |
| `messages.filter.toUserIds` | [消息管理](../framework_modules/Geex.Extensions.Messaging/src/Gql/MessageQuery.cs)传 `toUserId`, 只匹配调用者可管理的消息. 当前用户收件箱沿用原入口. |
| 查询角色成员 | `users(filter: { roleIds: { some: { eq: $roleId } } })`. 反查某个用户的角色时, 在 `users` 中选取该用户的 `roleIds` 或 `roles { id }`. |
| 模板功能示例按可提交状态排序 | `exampleEntity(sort: [{ submittable: descend }, { id: descend }])`. 用唯一键稳定同值顺序. |

对已有业务查询参数的场景, 客户端在首次加载/翻页/刷新时应传入相同条件. 当筛选条件变更时, 客户端应回到第一页. 泛型导航属性不自动进入筛选输入.

## 显式使用 PostFilter

[PostFilterField](../framework_modules/Geex.Abstractions/src/Gql/GeexFilterFieldExtensions.cs) 位于 `HotChocolate.Types`. 仅在属性依赖当前请求或已加载的关联对象, 且候选规模可控时使用.

[审批列表](../framework_modules/Geex.Extensions.ApprovalFlows/src/Gql/ApprovalFlowQuery.cs)根据当前请求身份判断表单编辑能力. 基础配置编辑还依赖活动节点. 在[实体](../framework_modules/Geex.Extensions.ApprovalFlows/src/Core/Entities/ApprovalFlow.cs)的 `CanEdit` 上用 `[AutoBatchLoadDependsOn(nameof(Nodes))]` 声明依赖.

```csharp
.UseOffsetPaging<ObjectType<ApprovalFlow>>()
.UseFiltering<ApprovalFlow>(fields =>
{
    fields.BindFieldsExplicitly();
    fields.Field(flow => flow.CreatorUserId);
    fields.Field(flow => flow.Status);
    fields.PostFilterField(flow => flow.CanEditForm);
    fields.PostFilterField(flow => flow.CanEdit);
})
```

只把列表根对象上可直接读取的属性交给 `PostFilterField`. 属性应能在本地同步求值. 避免在 getter 内逐行发起数据库或远程调用. 对 Geex 查询, 即使客户端只请求 `totalCount`, 筛选需要的导航也会按实际实体类型批量加载. 只声明字段且请求没有引用它时, 列表继续使用常规数据库筛选和分页.

```graphql
query EditableFlows($creator: String!) {
  approvalFlow(
    filter: { creatorUserId: { eq: $creator }, canEdit: { eq: true } }
    sort: [{ createdOn: descend }, { id: descend }]
    skip: 0
    take: 20
  ) {
    items { id name }
    totalCount
  }
}
```

1. 原查询的数据范围始终有效. 并列条件和 `and` 中可独立执行的条件先在数据库应用. 上例先按发起人缩小范围.
2. 若 `or` 包含后置字段, 则[筛选计划](../framework_modules/Geex.Abstractions/src/Gql/PostFilterPlan.cs)会在内存保留整个 `or`. 例如 `or: [{ canEdit: { eq: true } }, { creatorUserId: { eq: $creator } }]` 仍能命中其他发起人的可编辑项或该发起人的不可编辑项. 需要限制候选范围时, 将独立条件放在 `or` 外.
3. [执行器](../framework_modules/Geex.Abstractions/src/Gql/GeexQueryableFilterProvider.cs)按原有排序最多读取上限加一条候选记录. 若超过上限, 则请求返回 `errors[].extensions.code = POST_FILTER_LIMIT_EXCEEDED`, 并在 `extensions.limit` 提供上限. 缩小数据库筛选范围后重试. 调低 `take` 无法减少候选数.
4. 在限额内执行剩余条件, 再对同一匹配集合计算 `totalCount` 和 `skip`/`take`. 保留原排序. `UseSorting` 独立声明, 计算及后置字段不会自动成为排序字段.

[GeexCoreModuleOptions](../framework_modules/Geex.Abstractions/src/GeexCoreModuleOptions.cs) 的 `MaxPostFilterCandidates` 默认 1000, 合法范围为 1 到 2147483646. 它限制每个需要后置筛选的列表的候选数. `MaxPageSize` 只限制每页大小. 根据每条数据和关联集合的开销选择候选上限. 经常超限的条件宜改为数据库表达式或业务查询.

## 从旧版迁移

- 使用过 `ComputedField` 的项目应将计算逻辑保留在实体 getter 中, 在筛选输入中改用 `Field`. 可删除专为筛选创建的重复表达式和编译委托. 实体无需添加标记.
- 移除旧的 `GeexQueryablePostFilterProvider` 注册及 `WhereWithPostFilter` 调用. 原来标注为后置的字段逐个按上表归类. 新版 `PostFilterField` 只在当前过滤输入上显式声明, 不自动识别所有只读属性.
- 原有 `IDataFilter.PostFilterExpression` 作用于 ORM 实体过滤. 列表请求里的 `filter` 由 GraphQL 处理. 可见范围继续由服务端查询控制.
- 从变更后的宿主运行 `pnpm exec geex check --write`, 再运行 `pnpm exec geex check`. 如使用导出的 SDL, 两次命令都传入同一份 `--schema <path>`. 操作仍使用标准的 `filter`, 无需另传 `postFilter`. 本次新增输入不改变存储结构.
