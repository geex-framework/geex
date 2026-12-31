# 审批流

流程模板配置流程字段/节点字段/默认审批人/抄送人及流程分类. 创建实例时复制模板快照, 同时确定关联实体.

## 审批配置

专用 Mutation / `editSetting` / `ISettingService.SetAsync` 共用 [ApprovalFlowSettings](src/ApprovalFlowSettings.cs) 的取值规则. 两项配置均支持全局和租户层. 租户覆盖整项替换全局值. 恢复继承使用 [Settings](../Geex.Extensions.Settings/README.md#读取与写入) 的独立操作.

| 配置键 | 专用入口 | 通用入口的 `value` 示例 | 清空值 |
| --- | --- | --- | --- |
| `ApprovalFlowsTags` | `saveApprovalFlowTags(tags, revision)` | `["财务","采购"]` | `[]` |
| `ApprovalFlowsFlowSubmitConfig` | `saveFlowConfig(value, revision)` | `{"assets":{"useFlow":true,"defaultTag":"采购"}}` | `{}` |

两个专用入口都要求 `revision: String!`. 编辑前按配置键从[管理查询](../Geex.Extensions.Settings/README.md#管理端读写)一次取得 `value` 和 `writeTarget.revision`. 提交时原样回传目标版本. 若遇到 `Conflict`, 则编辑页应保留草稿, 经确认并成功回读后再允许写入. 写入需要支持事务的 MongoDB.

分类按提交顺序保存. 每项须为字符串, 去除首尾空白后不能为空或重复, 比较时区分大小写. `saveApprovalFlowTags` 返回保存后的列表, `approvalFlowTags` 查询生效列表.

上报配置以非空白模块名为键, 值为对象. 字段名区分大小写. 每个模块的 `useFlow` 必须是布尔值. `defaultTag` 可省略, 也可填写字符串或 `null`. 其他模块字段原样保留. 专用 `saveFlowConfig` 接收 JSON 文本, 通用入口直接提交 JSON 对象. 未配置的模块默认关闭.

两个配置都拒绝根值 `null`. 升级前检查全局及各租户的存量值, 尤其是对象形式的分类和字符串形式的 `useFlow`. 依照实际业务决定重新提交有效配置. 写入校验不会自动修复历史数据.

## 征询与通知

当办理人提交单人或多人征询时, `consultApprovalFlowNode` / `consultApprovalFlowNodeUsers` 应携带已审流程的 `revision`. 管理端征询使用 `consultApprovalFlowNodeUsers`. 单人调用仍可用 `consultApprovalFlowNode`. 直接调用 `Consult` / `ConsultUsers` 时使用相同依据. 若回执丢失, 则重试应沿用原版本. 已答复的旧请求不会重开一轮. 新一轮使用重新读取的版本, 答复仍由 `consultationId` 识别.

当详情页收到 `ApprovalFlow` 通知时, 页面应只读核对节点资格. 当发起窗收到 `ApprovalFlowTemplate` 通知且已有草稿时, 页面应在用户确认前保留原输入. 升级后请按宿主 Schema 重新生成客户端.

## 表单与办理

流程发起/模板编辑/流程配置共用[冲突恢复](../../docs/并发写入.md#冲突后的统一交互). 当模板或流程版本冲突时, 页面应保留原表单/附件和原版本. 若暂不刷新或重读失败, 则再次提交只应进入刷新流程. 当操作人确认刷新且同一目标的完整详情已读回时, 页面应换用新版本和对应节点. 审批人按新模板节点重新核对. 刷新成功后由操作人主动提交.

当办理窗在最前时, 当前窗应复核原流程和节点的办理资格. 若操作已失效, 则办理窗应停用原提交. 当操作人暂不刷新时, 办理窗应保留意见. 对同一失效状态, 办理窗应至多自动提示一次.

当发起向导确认模板已删除时, 向导应保留当前草稿并引导用户返回重选. 在确认模板可用前, 向导应禁用发起操作. 若只发生临时读取错误, 则向导应提供原模板的重试入口.

创建和编辑流程模板使用完整配置. 当 `tags` / 流程及节点的 `formFields` / 节点的 `carbonCopyUserIds` 省略或为 `null` 时, 模板应保存对应的空列表. 编辑时这会清空原列表. 普通字段的 `options` 同样可以省略或传 `null`. 若单选或多选字段缺少有效选项, 则服务端应拒绝整份配置.

若发起请求未提供有效节点, 则服务端应拒绝发起. 若表单值的键为空或没有对应字段, 则服务端应返回校验错误. 调用方更正输入后可用原请求号重试.

- 字段类型: Text/MultilineText/Select/MultiSelect/Date/User/File. 文件值为 BlobStorage 文件 ID, 日期值为 yyyy-MM-dd, 多选及文件保存多个值.
- 流程字段的 `AllowEdit` 控制办理期间是否可修改. 创建时填写完整流程表单; 办理期间仅发起人可以更新允许修改的字段.
- 节点表单由该节点审批人填写, 支持未来节点提前填写, 节点通过/驳回/转交后原表单只读. 节点通过时校验必填字段.
- 流程结束后表单只读. 多人征询保存每个人的请求和回复, 全部回复后继续办理. 转交和驳回复制节点表单快照及已有值.
- 当收件人打开回复时, 客户端应保留当前节点的 `pendingConsultationId` (替代 `canReply`), 调用 `replyApprovalFlowNode(nodeId, consultationId, message)` 时带回原值. 每次回复都应按当前租户和数据范围重新校验流程可见性. 若流程已不可见, 则接口应拒绝回复, 包括使用旧回执重发. 在可见范围内, 同一人同一问题重发相同答复只确认已有结果. 若原问题已答且内容不同, 则接口应返回 `SelectionChanged`. 仅存 `ConsultUserId` 且无征询历史的旧节点以节点 ID 标识原问题, 后续征询使用各自独立 ID.
- 当旧节点首次接受答复时, 节点应在同一事务中保存 `LegacyReply` 的用户 ID 和原文. 当原用户以节点 ID 重交原文时, 服务端应返回原成功结果. 该操作不再写日志/发通知/推进版本, 也不影响新题. 已由旧版本办结且没有答复凭据的节点保留原历史, 无需补造征询记录.
- 流程状态为 `Processing`/`Finished`/`Closed`, 分别表示审批中/正常完成/主动关闭. `ArchivedAt` 独立记录归档时间, 归档保留流程结果.
- 当前激活且已开始节点的实际审批人可调用 `closeApprovalFlow(nodeId, revision)` 关闭流程, 征询期间也可关闭. 关闭权限由节点审批人身份确定. 关闭后状态为 `Closed` 并立即归档, 保留表单/征询/日志快照, 通知显示已关闭并归档.
- 若驳回意见为空或只含空白, 则节点应拒绝本次驳回. 当节点通过或驳回时, `approvalTime` 应记录当前决定的时间. 当撤回生效时, 节点应清空该时间. 历史决定保留在办理日志中.
- 当审批人主动抄送或发起征询成功时, 节点应记为已查阅. 预置的抄送名单和通知回读不代表审批人查阅.
- 当审批人单独保存当前节点表单成功时, 节点应记为已查阅. 当审批人重复保存同一节点表单时, 系统应只保留一条查阅日志.
- 若节点表单保存失败, 则节点应保留原查阅状态. 当审批人预填未来节点或仅保存流程表单时, 节点应保留原查阅状态.
- 当全部征询对象回复后, 节点应保留查阅事实. 存量节点的查阅日志/征询明细/旧版答复凭据/征询及回复日志/主动抄送日志均可作为查阅依据, 无需补写历史数据. 仅有编辑日志时, 无法区分提前预填和办理期间的保存.
- 当审批人撤回已通过的节点时, 客户端应向 `withdrawApprovalFlowNode(nodeId, revision)` 提交作出该次审批后回读的流程版本. 若后续节点已经查阅, 则服务端应拒绝撤回.
- 当审批人确认一组新增抄送人时, 客户端应一次调用 `carbonCopyApprovalFlowNode(nodeId, userIds, revision)`. 将单人参数 `userId` 迁移为非空集合 `userIds: [String!]!`. 在 .NET 中使用 `node.CarbonCopy(userIds, revision)` 和 `node.Withdraw(revision)`.
- 若任一人无效或已在节点抄送名单内, 则服务端应拒绝整组抄送. 当整组校验通过时, 节点应按首次出现的顺序为去重后的每位收件人增加一条抄送记录. 可在返回的 `carbonCopyUserIds` 中核对完整名单.
- 当节点审批人执行抄送时, 消息标题应显示审批人昵称和流程名称.
- 若撤回或抄送所依据的 `approvalFlowById.revision` 已失效, 则服务端应返回 HTTP 409. 在操作人暂不刷新期间, 客户端应保留原选择并暂停提交. 当操作人确认刷新后, 客户端应清除过期选择, 等待重新确认人员.
- 当查询流程节点时, 首节点的 `previousNode` 和末节点的 `nextNode` 应分别返回 null. 更新操作后从宿主 Schema 重新生成客户端, 按可空字段读取相邻节点.
- 末节点通过后, 流程自动完成. 发起人仍可调用 `finishApprovalFlow(id, revision)` 手工结束已全部通过的流程, 并回传已审阅的流程 `revision`. 若版本过期, 则服务端应返回 HTTP 409 并保持原状态. 若仍有未办结节点, 则接口应拒绝结束.
- 若流程不存在或当前人不可见, 则编辑流程/保存流程表单/结束流程应返回 HTTP 400 和 `VALIDATION_ERROR`.
- 详情集中展示节点表单/抄送/征询和流程日志. 当前节点默认展开.
- 当切换可复用的详情页签时, 管理端应保留流程表单/节点表单/待抄送人员和办理意见.
- 当关闭有未提交输入的详情页签时, 管理端应先确认是否放弃这些输入.
- 在办理请求尚未结束期间, 管理端应阻止关闭该页签.

### 提交节点表单

审批人点击通过时, 客户端应只提交一次 `approveApprovalFlowNode`. 若需要同时提交表单, 则客户端应传入该节点的完整字段值. 单独保存草稿使用 `saveApprovalFlowNodeForm`, 允许暂缺必填项.

单独保存流程表单和节点表单时, 将打开详情时的 `approvalFlowById.revision` 随整份表单提交. 节点表单也使用所属流程版本. .NET 调用方改用 `flow.SaveForm(revision, values)` / `node.SaveForm(revision, values)`. GraphQL 调用方更新操作并重新生成类型.

```graphql
mutation SaveFlowForm($id: String!, $revision: String!, $values: [ApprovalFormValueInput!]!) {
  saveApprovalFlowForm(id: $id, revision: $revision, values: $values) { id }
}

mutation SaveNodeForm($nodeId: String!, $revision: String!, $values: [ApprovalFormValueInput!]!) {
  saveApprovalFlowNodeForm(nodeId: $nodeId, revision: $revision, values: $values) { id }
}
```

升级时, 将原来的 `nodeId` 和 `message` 两个根参数移入必填的 `request` 对象, 同时传入审批人核对的 `approvalFlowById.revision`. 例如 `{"request":{"nodeId":"...","revision":"...","message":"同意","values":[{"key":"reason","values":["已核实"]}]}}`. 将原来的 `markNodeAsViewed` 调用迁移到 `markApprovalFlowNodeViewed(nodeId)`. 标记已读后回读流程详情, 以已提交的版本展示流程并办理节点.

```graphql
mutation ApproveNode($request: ApproveApprovalFlowNodeRequest!) {
  approveApprovalFlowNode(request: $request) { id }
}
```

- 若省略 `revision`, 则 GraphQL 应拒绝请求. 历史流程详情的版本为 `""` 时按原值提交.
- 若流程版本在审阅后发生变化, 则服务端应在修改表单和执行关联业务回调前拒绝审批, 返回 HTTP 409. 流程表单/节点表单/抄送等操作都可能推进版本.
- 若审批通过的请求未得到成功确认, 则管理端应在成功回读详情前禁用再次提交. 关闭后重新打开弹窗仍需刷新.
- 当审批人在弹窗中点击刷新时, 详情页应重新读取流程. 回读失败时可在详情页重试读取.
- 若独立保存时流程版本已过期, 则服务端应返回 HTTP 409, 保留已提交的表单和日志.
- 当保存或审批发生版本冲突时, 详情页应提示刷新重填. 选择"暂不刷新"可查看和复制输入, 后续提交需先刷新.
- 在附件上传中或上传失败待处理期间, 详情页应将附件计入未保存的草稿. 当关闭或刷新会丢弃附件时, 页面应先征求确认. 若详情回读失败, 则页面应保留原上传控件以供继续处理.
- 当用户确认刷新且详情读取成功时, 详情页应载入最新表单和版本, 清除旧草稿及办理意见. 审批人需重新核对并主动确认.
- 若回读失败, 则页面应保留原版本和草稿供再次刷新.
- 当正常回读其他区段时, 详情页应保留基线未变且仍可编辑的草稿. 若草稿对应的已存表单也有变化, 则页面应先征求刷新确认, 避免把旧值绑定到新版本.
- 若办理结果未知且节点仍可办理, 则正常回读后再次打开通过弹窗时应恢复原意见.
- 若省略 `values`, 则节点应使用已保存的表单.
- 当 `values` 为 `[]` 时, 节点应按空表单校验必填字段.
- 若显式传入 `null`, 则节点应拒绝本次审批.
- 当审批通过时, 工作单元应在同一事务内提交最终表单和审批结果. 办理记录只为这次操作记一条通过日志, 另行保存草稿才记编辑日志.
- 若校验或关联业务回调失败, 则工作单元应保留上次已提交的表单及办理状态.

.NET 扩展将 `node.Approve(message, values)` 迁移到同一[请求契约](src/Abstractions/Requests/ApproveApprovalFlowNodeRequest.cs), 更新依赖后重新编译. 使用已保存的表单时省略 `Values`.

```csharp
await node.Approve(new ApproveApprovalFlowNodeRequest
{
    NodeId = node.Id,
    Revision = reviewedFlowRevision,
    Message = "同意",
    Values = finalValues
});
```

### 驳回/转交和关闭

当办理会使表单修改或待抄送人员失效时, 详情页应阻止本次办理. 点击保存表单或确认抄送, 也可点击放弃表单修改或移除待抄送人员. 通过时当前节点的表单随意见提交. 后续节点仍可编辑的草稿在办理后保留.

在 `approvalFlowById` 中读取 `revision` 和 `rejectTargetNodeIds`. 以下操作在原参数后增加必填的 `revision: String!`. 若版本已改变, 则流程应返回 409. 刷新并重新核对流程后再办理.

| GraphQL 操作 | .NET 调用 |
| --- | --- |
| `rejectApprovalFlowNode(nodeId, message, targetNodeId, revision)` | `node.BulkReject(message, targetNodeId, revision)` |
| `transferApprovalFlowNode(nodeId, userId, revision)` | `node.Transfer(userId, revision)` |
| `closeApprovalFlow(nodeId, revision)` | `flow.CloseAsync(nodeId, revision)` |

当选择驳回目标时, 客户端应仅列出 `rejectTargetNodeIds` 对应的有效节点, 包括当前节点. 当审批人驳回时, 流程应按顺序重新创建从目标到当前的每个有效步骤各一次. 转交后的步骤由接手人重办. 历史节点及原结论保留, 已经被替代的节点通过转交状态和驳回日志识别. 升级时应保留这些日志.

### 办理进度与通知

- 列表及导出按 `nodes.isEffective` 统计有效节点, 包括尚未开始的步骤. 详情保留历史. 当用户办理成功时, 详情应刷新原列表的已生效查询.
- 当发起人打开新流程的编辑入口时, 列表和编辑页应按 `canEdit` 判断是否可以修改基础配置. 流程表单另用 `canEditForm`.
- 若刷新将使未提交内容失去编辑资格, 则详情应等待明确放弃后再替换原草稿.
- 当驳回时, 消息应覆盖发起人和目标到当前节点的全部抄送人, 排除实际操作者, 每人一份. 重办人另收待办. 订阅者改用 `ApprovalFlowNodeRejectedEvent.Nodes` 读取本次全部有效退回节点, 包含当前节点. 原 `ApprovalFlowNodeBulkRejectedEvent` 已移除.
- 当中间节点通过时, 消息应指明节点和流程仍在办理. 当终审通过时, 发起人和终审抄送人应收到一次完成结果. 节点办理人不重复收到本人动作的抄送.

### 编辑流程配置

当发起人修改已启动的首节点审批人时, 流程应保留原节点及已读记录. 接手人收到新节点的待办通知, 新节点初始未读. 若首节点仍在征询, 则流程应拒绝改派. 未来节点直接更新配置, 启动时再通知审批人.

升级时, 在 `approvalFlowById` 的详情选集中保留 `id` 并加入 `revision`, 按宿主 Schema 重新生成客户端. 当发起人修改流程名称/描述或节点配置时, 客户端应将打开编辑页时读取的 `id` 和 `revision` 原样传入 `EditApprovalFlowRequest`. 历史记录缺失版本或版本为空时, 详情返回 `""`, 首次实际修改后才生成新版本.

调用 .NET 的 `flow.Edit(request)` 时, 请将同一份详情中的流程 ID 和版本分别赋给 `request.Id` 和 `request.Revision`. 若 `request.Id` 与 `flow.Id` 不一致, 则流程应在修改任何数据前拒绝编辑, 即使版本相同或均为 `""`.

若编辑期间发生抄送等操作并推进了流程版本, 则服务端应以版本冲突拒绝旧配置. 客户端应保留输入供用户和最新详情核对. 再次编辑时从已提交的详情读取版本, 因为 Mutation 返回值可能早于事务提交.

## 按用户筛选流程

"审批事项"展开筛选后可按当前办理人或流程参与人查询. 在 [GraphQL 列表](../../docs/GraphQL列表筛选.md#按办理人参与人和收件人查询) 中, 将用户 ID 传给 `approvalFlow` 的 `request`.

- `activeAuditUserId` 匹配未归档的处理中流程. 节点的流程序号须等于该流程的当前步骤且节点尚未完成. 同一用户在后续步骤的任务不会提前进入结果.
- `stakeholderUserId` 匹配发起/审批/征询/抄送/订阅中的任一关系. 同一流程命中多种关系时只返回一次.
- 两个条件可指定不同用户. 查询在当前可见范围内取交集, 之后再计数和分页. 如需单独按发起人查询, 使用 `creatorUserId`.

## 按编辑能力筛选流程

[流程列表](src/Gql/ApprovalFlowQuery.cs)的 `filter.canEditForm` 使用当前请求身份和办理状态判断表单是否可改. `filter.canEdit` 还会检查活动节点是否为未完成的首节点. 这两个条件使用[显式 PostFilter](../../docs/GraphQL列表筛选.md#显式使用-postfilter), 只请求总数时也能使用. 在外层并列传入 `creatorUserId`/`status` 等条件可以减少候选记录. 两个字段均不参与排序. 保存时仍由流程重新判断办理条件和版本.

## 直接审批

实体实现 `IApproveEntity` 和 `IRevisioned`, GraphQL 扩展实现 [IHasApproveMutation<T>](src/Abstractions/IHasApprovalMutation.cs). 通过 `descriptor.Field(x => x.Submit(default!, default)).Authorize(...)` 为每个直审字段绑定对应权限. 上报/审批/撤回/反审批分别对应 `Submit`/`Approve`/`UnSubmit`/`UnApprove`. 四项操作均传非空 `RevisionTarget[] targets`, 每项取自选中行的 ID 和版本. 若有版本失效, 则整批操作应返回冲突. 若其中存在不可访问的记录, 则整批操作应返回错误. 若选中尚未上报的记录, 则撤回应拒绝整批请求. 若选中未通过审批的记录, 则反审批应拒绝整批请求.

服务端调用[工作单元扩展](src/Abstractions/DirectApprovalExtensions.cs). 用调用者实际审阅的版本构造 `targets`. 每次操作完成后重新读取版本. 业务入口逐动作授权, 在所属工作单元完成保存.

```csharp
var targets = new[] { new RevisionTarget(request.Id, request.Revision) };
await work.SubmitAsync<Order>(targets, request.Remark, cancellationToken);
```

直接调用实体的 `Submit<T>`/`Approve<T>`/`UnSubmit<T>`/`UnApprove<T>` 的代码应改用工作单元入口. 当调用方反审批并要求重新提交到待审批状态时, 应调用 `await work.UnApproveAsync<Order>(targets, remark, backToSubmitted: true)`. 默认反审批回到草稿. 调用方仍负责授权和提交工作单元.

实体应将审批状态和意见的公开属性设为私有写入, 通过显式接口实现提供审批模块需要的赋值路径. 原 BSON 字段和 GraphQL 读取方式保持不变.

```csharp
public ApproveStatus ApproveStatus { get; private set; }
public string? ApproveRemark { get; private set; }
ApproveStatus IApproveEntity.ApproveStatus { get => ApproveStatus; set => ApproveStatus = value; }
string? IApproveEntity.ApproveRemark { get => ApproveRemark; set => ApproveRemark = value; }
```

审批/撤回/反审批分别用 `ApproveAsync<Order>`/`UnSubmitAsync<Order>`/`UnApproveAsync<Order>`. 旧版直审 Request 和直接调用 Mutation 的代码迁到这四个入口. 若存在独立的节点审批流程, 则仍从流程的活动节点办理.

将 Mutation 的 `ValidateDirectApproval` 迁入 `IDirectApprovalRule<Order>`, 在业务模块注册 `context.Services.AddScoped<IDirectApprovalRule<Order>, OrderApprovalRule>()`. 两种入口都先用 `LoadReviewed` 校验可见范围和版本, 再对每种匹配的契约按注册顺序执行 `Validate(IUnitOfWork work, DirectApprovalAction action, IReadOnlyList<Order> entities)` 并逐项校验状态. 规则只读检查整批记录, 发现冲突时抛出业务异常. 全部通过后才修改状态和备注, 每个去重后的目标产生一个领域事件.

例如 `Order` 实现了同时继承 `IApproveEntity` 和 `IRevisioned` 的 `IOrder`. 无论调用 `SubmitAsync<IOrder>` 还是 `SubmitAsync<Order>`, 都会执行注册在 `Order`/符合直审约束的基类/`IOrder` 上的规则. 同一规则只需注册在适用的契约上. 同一次调用中, 每个注册项收到一次与该契约匹配的完整批次. 共享规则放在公共契约上, 独有规则放在具体类上. 规则之间不依赖跨类型的执行顺序.

直审事件以每条记录的具体运行时类型为泛型参数. 通过接口上报 `Order` 的订阅方使用 `EntitySubmittedEvent<Order>`. 升级时检查原来按接口订阅的处理器. 这项约定仅适用于工作单元直审及其 GraphQL 入口.

客户端读取 `approveStatus`/`submittable`/`revision`. 将四项操作的 `ids` 替换为 `targets: [RevisionTargetInput!]!`, 每项包含 `id` 和 `revision`. 上报后重新查询再审批. 撤回后即使再次上报到同一状态, 原审批确认也已失效. 从实际宿主 Schema 重新生成客户端.

## 业务集成

通过 `AssociatedEntityType` 注册业务实体及回调. 实例创建时传入实体类型及 ID. 当关联实体实现 `IRevisioned` 时, 调用方应从原详情传入 `AssociatedEntityRevision` (GraphQL 为 `associatedEntityRevision`). 模板版本 `TemplateRevision` 单独校验. `ResolveOrgCode` 从业务对象确定组织范围.

当流程启动时, 审批模块应上报关联实体. 当流程终审通过时, 审批模块应在事务内取得流程写入权, 将关联实体转为已审批后调用 `OnApprove`. 当审批人关闭流程时, 审批模块应在同一事务内撤回关联实体的上报后调用 `OnClose`. 两个回调都能读取已转换的实体.

关联审批需要同时指定 `associatedEntityType` 和非空白的 `associatedEntityId`. 只保留其中一项的存量流程属于关联信息不完整的流程. 请先根据原业务记录核实并补全关联信息, 再重新读取流程办理.

- 若关联信息不完整, 则审批模块应拒绝启动流程.
- 若关联信息不完整, 则审批模块应拒绝终审.
- 若终审因关联信息不完整被拒绝, 则节点表单应保留原草稿.
- 若终审因关联信息不完整被拒绝, 则审批模块应保留原办理记录.
- 若关联信息不完整, 则审批模块应拒绝关闭流程.

升级到 v11 时, 外部程序集中的 `ApprovalFlowAssociatedEntityType` 派生类将这两个方法改为 `protected override Task`, 仅保留附加业务. 移除手工改状态和重复发布审批事件的代码. 业务入口通过节点操作办理关联流程. 若回调抛出异常, 则审批模块应回滚事务. 已回滚的工作单元会拒绝再次保存, 重试时请新建工作单元.

关联流程的终审在保存时发布 `ApprovalFlowFinishEvent`. 若处理失败, 则工作单元应回滚本次审批和关联实体的修改, 保留原活动节点. 重新办理前, 使用新工作单元读取当前状态. 外部渠道或独立事务中的操作有自己的提交结果. 业务处理器应使用稳定的业务请求号核实这些结果, 重试时复用同一请求号.

关闭前关联实体必须处于已上报状态. 关闭时审批模块发布对应业务类型的取消上报事件和 `ApprovalFlowClosedEvent`. 若领域事件处理或保存失败, 则工作单元应回滚本次关闭.

关联对象只保留一个尚未被替代的流程. 状态为 `Closed` 且尚未关联替代流程时可重新发起, 并允许选择新模板. 新流程创建与旧流程关联在同一事务中完成, 旧流程保留 `Closed` 状态, 保留已有归档时间或在衔接时填写归档时间, 并记录替代流程. `ApprovalFlowAssociation` 使用对象键及前序流程 ID 的唯一索引约束首次创建和后续重报的竞争. 流程/节点保存时同时校验版本, 数据库需要支持事务.

关联类型通过 `Summarize(ApprovalFlow flow, IApproveEntity entity)` 提供详情摘要. 自定义类型迁移时增加第一个流程参数, 调用 `base.Summarize(flow, entity)`. 默认结论取该次 `flow.Status`, `Processing` 对应 `Submitted`, `Finished` 对应 `Approved`, `Closed` 对应 `Default`. 归档和重报不改变旧流程结论, 已有流程可直接按状态读取. 对具备独立申请记录的业务, 关联类型应按 `flow.Id` 从该次申请快照补充业务字段及自定义结论.

[ApprovalFlow.Start](src/Core/Entities/ApprovalFlow.cs) 统一校验关联对象和前序流程. 当宿主通过 `createApprovalFlow` 关联指定了 `StartPermission` 的类型时, 服务端应校验该业务权限. 专用业务入口在自身字段声明权限. 当已完成流程关联的外部操作确实失败时, 业务类型可重写 `CanReplaceFinishedFlow` 核实原记录. 当后续申请提交成功时, 旧流程应保留 `Finished` 状态并通过 `ReplacedByFlowId` 指向后续流程. 若发现同一对象存在多个尚未替代的历史流程, 则服务端应拒绝新建并提示核对. 升级前按租户/类型/实体 ID 逐项核对这些历史关系.

流程和节点都实现 `IRevisioned`. 自身持久化字段变化在保存时自动推进版本, 相同节点配置重复编辑会保留当前版本. 节点配置变更/查阅或新增流程参与人还会标记父流程, 以使旧的流程版本失效. 保存相同表单仍会新增办理日志, 重复启动节点仍会发出启动事件, 这些动作也参与版本校验. 版本冲突时, 服务端抛出 `RevisionConflictException`, GraphQL 返回 HTTP 409 及 `errors[].extensions.code = "Conflict"`. 当前事务回滚, 再次办理前应读取最新状态.

升级时, 直接调用 `ApprovalFlow.Touch()` 的 .NET 扩展需要重新编译. 若修改的是流程自身字段, 删除该调用即可. 若只修改关联记录或写日志且需要使旧流程版本失效, 引入 `MongoDB.Entities` 并对已跟踪的流程调用 `flow.MarkRevisionChanged()`.

### 独立审批的发起与重试

当未指定关联类型且关联编号为空时, 审批模块应按独立审批办理. 空编号包括省略字段/`null`/空串和仅含空白的字符串. 当读取独立审批时, 服务端应将空编号返回为 `null`. 存量空编号无需迁移. 重试时请沿用首次提交的关联编号. 例如首次提交空串后改用 `null`, 服务端会按同号不同内容拒绝请求.

通过 GraphQL 独立发起时, 调用方应为一次申请生成一个带连字符的非空 UUID, 例如在首次提交时调用 `crypto.randomUUID()`. 将它放入 `createApprovalFlow` 的 `request.requestNo`. 同一向导内的重试沿用原号和原输入. 当经办人另开向导发起新申请时, 客户端应生成新号. 关闭或重载页面会结束本次向导, 若此前未收到回执, 请先在已发起列表核对结果.

- 当发起人使用同号同参重试时, 服务端应在当前租户/发起人及可见范围内返回原流程. 匹配依据是首次提交的内容. 以后修改模板或办理流程不影响识别. 新申请仍校验所选模板的版本.
- 若宿主未注册 `ICurrentTenant`, 则审批模块应在宿主范围内核对请求号和组织引用. 同一工作单元中的重试与提交后的重试均将空串和 `null` 识别为宿主租户编码.
- 当回执未确认时, [发起向导](../../frontend_libs/geex-module-schematics/files/extensions/approval-flows/components/start-flow/start-flow.component.ts)应锁定已提交的表单/附件/审批节点和模板版本. 点击提交按原内容重试. 若申请已被明确拒绝且服务端核实原号未登记, 则服务端应在校验错误或冲突的 `extensions.unregisteredRequestNo` 返回该请求号. 只有收到与原号一致的单一拒绝时, 向导才允许更正输入或重新核对模板. 原号已登记/并发登记失败/回执不明时, 继续核实原请求.
- 若已受理的同号请求携带不同内容, 则服务端应拒绝提交. 先查看已发起的申请, 确定还需要另一份申请后再另开发起窗口.
- 若两次同号请求同时进入保存, 则数据库应只提交一份流程及其节点和日志. 遇到冲突先核对结果, 继续核实时使用原号和原内容.
- 关联审批仍使用关联对象和前序流程确定提交目标. 直接使用 C# 的 `uow.Create(request)` / `Start()` 每次都创建新实例. 需要独立发起重试语义的外部调用请走上述 GraphQL 入口.

升级时应同步生成客户端并切换两套向导. 缺少有效请求号的独立发起会收到校验错误. MongoDB 须支持事务. [流程索引](src/Core/Entities/ApprovalFlow.Convention.cs)只约束带 `StartRequestNo` 的文档, 键为租户/发起人/请求号. 首次请求的摘要与流程保存在同一文档. 存量流程无需补号, 也无法据此匹配升级前的回执.

### 创建流程实例

在 V11 升级创建/编辑模板和直接发起审批的调用时, 将 `OrgCode` 输入替换为 `Organization = new OrganizationReference(org.Id, org.Code)`. GraphQL 传 `organization: { id, code }`. 取值来自选择时的同一条组织记录. 若编码已指向其他组织, 则用户应刷新并重新选择. 流程和模板仍按 `OrgCode` 存储和查询. 套用指定组织的模板时, 传入 `TemplateId` 和 `TemplateRevision`, 组织由模板提供. 关联业务实体的范围按 `ResolveOrgCode` 确定.

内置 `StartApprovalFlowService` 接收 `entityRevision` 和 `readEntity`, 用于关联业务实体的版本检查和冲突重读. 向导用 `registerModalForm` 保护当前步骤和已填写步骤. 当用户返回时, 向导应先确认是否放弃未保存的输入. 当用户选择继续编辑时, 向导应保留当前步骤和已填内容. 在创建请求尚未完成期间, 向导应阻止离开. 由审批事项列表发起时, 列表在成功向导关闭后刷新一次.

模板描述和节点角色用于展示. 当 C# 创建或编辑模板时, [模板与节点](src/Core/Entities/ApprovalFlowTemplate.cs)应将未提供的描述及角色保存为空串. 若历史文档缺少这些字段或字段值为 `null`, 则列表和详情应统一返回空串. 无需批量回写历史文档. GraphQL 创建和编辑请求仍须提供 `description` 和各节点的 `auditRole`. 节点审批人由 `auditUserId` 决定.

使用当前工作单元的 `uow.Create(new CreateApprovalFlowTemplateRequest { ... })` 创建模板. 模板可以暂缺默认审批人. 创建实例时, [ApprovalFlow](src/Core/Entities/ApprovalFlow.cs) 按当前用户的可见范围重新读取模板.

| .NET 入口 | 适用场景 | 节点审批人 |
| --- | --- | --- |
| `uow.Create(template)` | 沿用模板名称和描述, 无流程表单和关联对象. 节点表单可在办理时填写. | 每个节点都须有默认审批人. |
| `uow.Create(request)` | 自定义流程, 或通过 `TemplateId` 套用模板. 可填写流程表单或关联业务对象. | 按节点顺序指定. 套用模板时, 未传或空白的审批人 ID 使用该节点默认值. |

例如, 为两级模板指定第一位审批人并沿用第二位默认审批人.

```csharp
var flow = uow.Create(new CreateApprovalFlowRequest
{
    Name = template.Name,
    TemplateId = template.Id,
    TemplateRevision = template.Revision,
    Nodes = [new() { Id = template.Nodes[0].Id, AuditUserId = reviewerId }, new() { Id = template.Nodes[1].Id }]
});
await flow.Start();
await uow.SaveChanges();
```

- 当请求指定模板时, 调用方应从同一份模板详情读取 `revision` 和各节点 `id`. 请求提交 `templateRevision` 和按原顺序排列的节点 ID. 节点名称/角色/抄送人和节点表单定义取自模板.
- 当编辑模板时, 客户端应传入模板详情的 `revision`. 若模板版本冲突, 则服务端应以 409 拒绝本次操作. 客户端在确认舍弃旧草稿后重新读取模板, 重新选择审批人.
- 升级时重新生成客户端. 存量模板缺少版本时返回空串, 首次写入推进版本. 上线前核对存量模板中每个节点的 ID 非空且在模板内唯一. 独立的自定义流程无需模板版本.
- 若任一节点的最终审批人 ID 为 `null`/空串/纯空白, 则流程应在挂接前拒绝创建. 升级后, 使用未配齐审批人的模板时, 请改用上例补齐人员或维护模板默认值.
- 创建流程时, 工作单元应分别登记发起人 (`Create`)/各节点实际审批人 (`Participate`)/抄送人 (`CarbonCopy`). 同一用户的同一身份只登记一次, 不同身份分别保留.
- 当流程关闭时, 系统应向全部已登记的参与人发送关闭通知, 每人一份.

两种入口都在创建时复制快照. 调用方从返回的流程及其 `Nodes` 读取实际配置和 ID. .NET 调用方创建后调用 `Start()` 启动流程, GraphQL 的 `createApprovalFlow` 已包括此步骤. 直接调用流程或模板构造函数的 .NET 项目需传入当前 `IUnitOfWork`.

### 审批节点名称

无模板发起时, 每个节点都需要业务名称和审批人. 例如申请差旅时, 可传 `nodes: [{ name: "部门审核", auditUserId: managerId }, { name: "财务复核", auditUserId: financeId }]`. [节点实现](src/Core/Entities/ApprovalFlowNode.cs)同时服务于独立审批和关联审批.

- 若自定义节点的 `name` 缺失/为 `null`/为空串或纯空白, 则流程应在挂接前按请求数组的实际顺序提示第几个节点缺少名称. 第一个节点从 1 开始计数. 客户端提供的 `index` 和 `isFromTemplate` 不影响校验.
- 若创建因缺少名称被拒绝, 则本次请求不应留下流程或待办. 独立发起时, 调用方可补齐名称并沿用本次未被受理的请求号.
- 当发起人套用模板时, [流程](src/Core/Entities/ApprovalFlow.cs)应在核对模板版本和节点 ID 后使用模板中的节点名称. 请求可省略节点名称. 若模板本身缺少节点名称, 请先修正模板.
- 当发起人编辑流程时, 流程应在改派或修改配置前校验全部节点名称.

升级 .NET 调用方时, 创建自定义节点请在 `ApprovalFlowNodeData.Name` 中提供名称. 已有节点的 `ApprovalFlowNode.Name` 改为只读, 修改流程配置请使用带版本的 [流程编辑入口](#编辑流程配置). GraphQL 的 `ApprovalFlowNodeDataInput.name` 继续允许模板请求省略, 详情的 `ApprovalFlowNode.name` 始终返回非空字符串.

若存量实例的名称缺失或仅含空白, 则节点应按当前顺序展示为 "审批节点 1"/"审批节点 2" 等. 活动节点和历史节点使用同一规则. 读取详情不写回代用名称, 无需批量迁移. 办理时仍使用原节点 ID/审批人和已审阅的流程版本.

### 人员与组织范围

发起人/审批人/抄送人及表单人员必须是当前租户的启用用户. 若流程指定组织, 则服务端应校验发起人和节点参与人的组织成员关系. 流程模板保存和发起时分别检查所选人员. 在其他租户工作的 Superadmin 需要退出, 在登录页选择该租户并使用该租户的成员账号发起流程.

`ApprovalFlowTemplate` 按当前租户及可见组织过滤. 未指定组织的模板在本租户内共享. 指定组织后, 维护人和已指定的节点参与人须属于该组织. 当用户套用指定组织的模板时, 流程应沿用模板组织. 若关联对象或流程指定了其他组织, 则服务端应拒绝发起.

当维护人编辑指定组织的模板时, 服务端应核对所选组织的 ID 和编码. 若模板仍归属原组织, 则编辑模板应保留组织版本. 当模板新增或变更为非空组织归属时, 服务端应将目标组织纳入同一事务的版本检查.

`ApprovalFlowTemplate` 和 `ApprovalFlow` 实现 `IOrgFilteredEntity` 和 `ITenantFilteredEntity`, 由 [Identity](../Geex.Extensions.Identity/src/IdentityModule.cs) 自动发现. 当组织移动或改码时, Identity 应在操作返回前按每个受影响组织的租户和原编码更新模板及所有状态流程的 `OrgCode`. 无组织的共享模板保持原样.

例如在同一工作单元内为 A 创建模板甲, 将 A 改为 B, 再新建 A 并为其创建模板乙. 模板甲在改码返回时就属于 B. [统一保存后](../Geex.Tests/FeatureTests/ApprovalFlowLifecycle.Organization.Tests.cs), 模板甲仍属于 B, 模板乙属于新 A. 删除检查分别按 B 和 A 的当前引用判断.

若同租户的模板或任意状态的流程仍引用待删除组织或其下级组织, 则 Identity 应拒绝删除整棵子树. 这也适用于成员已转出的组织和已归档的流程. 移动组织或改码可保留原有归属. 若其他 `IOrgFilteredEntity` 实体引用了这些编码却缺少租户契约, 则 Identity 应拒绝删除, 直至可以确定引用的租户范围.

升级前按实际归属为存量租户模板补齐 `TenantCode`, 并核对 `OrgCode` 和节点人员. 空租户编码归宿主. 跨租户复用相同流程时, 在各租户内分别配置模板及人员.

前端 [StartApprovalFlowService.open(context)](../../frontend_libs/geex-module-schematics/files/extensions/approval-flows/components/start-flow/start-flow.component.ts) 接受标题/提示/实体上下文/预选模板及创建回调. 向导按模板保存返回上一步前的草稿.

- 从模板行发起时, 传入 `templateId`. 若该模板位于首页之外且仍可用, 则向导应在当前页额外展示并选中它. 通知复核和主动筛选的处理见[并发写入](../../docs/并发写入.md).
- 标签查询单独更新下拉选项. 当经办人已选择其他模板时, 迟到的初始响应不得改变本次发起的目标.
- 当创建成功时, 向导应记录服务端返回的流程 ID 并显示结果. 若传入 `onCreated`, 则向导应按该 ID 通知调用方一次. 在结果步骤, 向导不得再次提交本次申请. 独立审批可以另开向导再次使用同一模板.

业务页面通过 `approvalFlowByEntity` 查询 `ArchivedAt` 为空的流程, 然后进入审批事项详情. 审批事项列表通过 `QueryApprovalFlowRequest.Status` 和 `Archived` 分别筛选流程结果与归档情况.

数据库迁移 `639288672498274456` 统一已有终止记录的状态存储, 保留归档时间/替代关系/操作人及日志. 启用 `GeexCoreModuleOptions.AutoMigration` 的宿主在初始化时执行; 手动管理迁移的环境需在启用本版接口前执行该迁移.

开发验证使用 `Geex.Tests` 中的 `ApprovalFlowLifecycleTests`. 运行前构建测试项目, 将 `GEEX_APPROVAL_TEST_MONGO` 指向独立的本地 MongoDB 副本集数据库 (库名以 `geex_approval_` 开头), 将 `GEEX_APPROVAL_TEST_REDIS_PORT` 指向独立 Redis, 并将 `ASPNETCORE_TEST_CONTENTROOT_GEEX_TESTS` 设为测试构建输出目录. 单独运行时可用 `GEEX_APPROVAL_TEST_EVIDENCE` 指定接口请求/响应记录目录. 启用 `PP_BACKEND_EVIDENCE` 时仅写入[统一 GraphQL 记录](../../scripts/testing/practices.md). 测试数据由该独立环境的创建方统一回收, 单次验证结果保存在 `.test-evidence/<runId>/`.

PIMS 合同集成及验收边界见 PIMS 的 `docs/requirements/baselines/审批流扩展与合同接入.md` 和 `M-DEV-AF-001` 记录.

## 开发期检查

当审批人提交意见后, 通过 `approvalFlowById` 回读节点状态. 若 `withdrawApprovalFlowNode` 被拒绝, 核对后续节点是否已经查阅及诊断中的 `unitOfWork.scope`. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/approval-flows) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
