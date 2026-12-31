# Geex.Extensions.Payments

在宿主启用 [PaymentsModule](src/PaymentsModule.cs) 后, 通过 GraphQL 办理交易或从业务代码调用 `IUnitOfWork.Request`. [管理端 SDK](../../frontend_libs/geex-extensions-payments/README.md) 提供列表操作和原号恢复示例.

## 业务订单归属

当 .NET 调用方按原退款请求号重试时, 申请应保留原 `ClientSn`/`Amount`/`BusinessRequestId`. 独立退款的 `BusinessRequestId` 为空. 若改为关联业务审批, 则经办人应先核实原退款的处理结果, 再为确需另办的申请分配新号.

若业务订单在首次登记前已变更或删除, 则收款接口应在核实租户内原号未登记后随冲突返回匹配本次请求的 `extensions.unregisteredRequestNo`. 仅在号码匹配时刷新订单. 若刷新后原订单已不存在, 则经办人应停止收款. 订单仍可收款时, 重新核对后再换号. 普通 409 可能发生在登记之后, 此时保留原号/原金额/所审版本, 以同一请求核实结果.

升级前停写并核对每笔退款的 `PaymentId`/`ClientSn`/租户. 若退款无法匹配原支付单, 则 `payment_attempts` 应在重算额度前要求核账. 已执行过该迁移的库需另行按渠道记录核对异常关联与实退/在途占额, 迁移不会自动重跑.

业务模块注册 [IPaymentOrderSource](src/Abstractions/IPaymentOrder.cs) 后, `managedByOrder` 和交易操作共用同一批量查找规则. 默认按原订单号区分大小写. 当业务主键有多种等价表示时, 由该来源实现 `NormalizeId` 并以规范值查询. 规范化只在本来源匹配时生效, 交易保留原始订单号.

## 判断请求是否已登记

新支付或退款申请在登记前未通过金额校验时, GraphQL 错误的 `extensions.unregisteredRequestNo` 给出被拒的请求号. 修改金额前先核对该值与本次提交的号码. 若已登记的请求号改参重放, 则接口应拒绝重放并保留原记录. 若未收到明确的未登记标记, 则调用方应按原号和原参数查询或恢复处理.

## 存量收钱吧退款

升级前按渠道回执核对原支付总额和退款明细. 收钱吧金额须为正数, 能精确换算为整数分且不超过 99999999.99 元. 若历史实收记录为 `1.005` 元或超出上限, 即使本次只退 `1` 元, [支付模块](src/Core/Handlers/PaymentAttempts.cs)也应在新申请占额前拒绝并返回 `unregisteredRequestNo`. 经办人需先核对渠道实收和账务记录, 系统不会自动舍入或改写历史金额.

对已登记待发的退款, 领取发送权时仍须核对两笔金额. 若无法核对, 则保留原号和已有占额, 不向渠道发起退款. 同号回读和已发送交易的查单仍可用于核账. 业务模块可在发起审批前调用 `payment.Provider.ValidateRefundAmounts(payment.Amount, request.Amount)`.

## 关闭和撤销独立支付

升级到 v11 时, 把只传流水号的调用改为传入同一份支付快照的 `clientSn` 和 `revision`. GraphQL 的 `ClosePaymentRequest` 和 `RevokePaymentRequest` 均要求这两个字段为 `String!`. 存量记录尚未建版时, 按查询返回值传入空串.

```csharp
var result = await work.Request(new ClosePaymentRequest(row.ClientSn, row.Revision));
```

撤销使用 `new RevokePaymentRequest(row.ClientSn, row.Revision)`. 业务订单管理的交易由原业务处理.

- 当操作人确认关闭或撤销时, [处理器](src/Core/Handlers/PaymentHandler.cs)应按审阅版本与到期任务竞争同一笔支付的处理权.
- 若审阅版本已失效, 则服务端应在调用渠道前返回冲突. 经办人重新读取后再决定是否操作.
- 若记录证明从未领取发送且没有渠道凭据, 则支付模块应直接结束该单.
- 对需要请求渠道的交易, [支付模块](src/Core/Handlers/PaymentAttempts.cs)应在独立事务提交处理权后调用渠道. 结果单独保存, 外层事务回滚不会撤销已确认的渠道结果.
- 若调用超时/进程中断或收到不匹配的回执, 则经办人应通过 `syncPayment` 核实原流水. 到期任务也会查单. 若已取得终态, 则支付模块应按核实结果结算.
- 若查单仍无终态, 则支付模块仅可在两分钟保护期结束且渠道重新确认可取消后释放原处理权. 再次人工操作使用重新读取的版本.

实现 [IPaymentProvider](src/Abstractions/IPaymentProvider.cs) 时, `CancelPaymentAsync` 和 `RevokePaymentAsync` 通过 [PaymentProviderResult](src/Abstractions/PaymentProviderModels.cs) 返回渠道结论.

| 渠道结论 | 返回值 | 支付模块处理 |
| --- | --- | --- |
| 原交易已确认关闭或撤销 | 仅 `Success = true` | 记录结果 |
| 渠道明确拒绝本次操作 | 仅 `ConfirmedRejected = true` | 释放处理权, 提示重新核实 |
| 未确认或回执与本次操作不符 | 两项均为 `false` | 保留处理权, 等待查单 |

升级自定义适配器时, 原来仅返回 `Success = false` 的分支应核对拒绝凭据. 若不能确认拒绝, 则适配器应保留未确认结果. 若两项均为 `true`, 则支付模块应按未确认处理.

新增的可选 BSON 字段 `Cancellation` 记录本次操作的审阅版本/操作类型/开始时间. 存量支付无需补写该字段. 滚动升级前先停用旧版交易写入和到期任务, 避免旧处理器忽略在途操作.

## 核实异常收款

当操作人确认 `ReviewRequired` 支付单时, 客户端应提交审阅时同一行的 `clientSn` 和 `revision`. 升级到 v11 时, 将只传流水号的调用改为 `confirmPaymentReview(request: $request)`. 变量类型为 `ConfirmPaymentReviewRequest!`, 两个字段均为 `String!`. .NET 调用示例见下.

```csharp
var result = await work.Request(new ConfirmPaymentReviewRequest(row.ClientSn, row.Revision));
```

- 若待核实单的版本已变化, 则服务端应在查单前返回 HTTP 409 和 `RevisionChanged`. 请刷新后重新核对交易号.
- 若渠道无法确认同一笔扣款, 则支付单应保持待核实状态.
- 当已确认的支付单再次收到确认请求时, 服务端应直接返回原结果, 避免重复履约.

## 支付与退款回执

渠道回执在单次结算中复用已核实租户/业务号和渠道的交易记录. 外部代码仍可通过工作单元发送 `CompletePaymentRequest` 或 `CompletePaymentRefundRequest`. 内置回调直接调用同一结算逻辑. 若应用通过拦截完成请求联动业务, 则升级时应改为处理 [支付成功](src/Abstractions/Events/PaymentSucceededEvent.cs)/[异常收款](src/Abstractions/Events/PaymentReviewRequiredEvent.cs)/[退款成功](src/Abstractions/Events/PaymentRefundSucceededEvent.cs)或[退款失败](src/Abstractions/Events/PaymentRefundFailedEvent.cs)事件.

### 并发退款回执

当同一租户下同一笔退款收到多份有效成功回执时, [支付模块](src/Core/Handlers/PaymentAttempts.cs)应只把预留金额转为实退一次. 若先行事务回滚, 则后到的回执可继续结算.

[独立事务重试](../../docs/并发写入.md#幂等与重试)只覆盖支付模块的本地读写. 发送支付或退款请求的渠道调用在重试之外.

- 若保存时发生版本冲突或唯一键冲突, 则支付模块应在新工作单元内重新核实原单.
- 若 MongoDB 报告写冲突 (112), 则支付模块应先释放当前工作单元, 再用逐次增长的随机间隔重试.
- 若提交结果未知, 则只有持有原事务的持久化层可以重试提交. 即使同时收到 112, 支付模块也不会重新执行业务.
- 若等待被取消或 4 次重试后仍有冲突, 则支付模块应向调用方报告失败.

未收到成功应答时, 请用原退款请求号核实结果. [回执并发与重送用例](../Geex.Tests/FeatureTests/Payments.Attempts.Tests.cs)覆盖先行事务提交/回滚和重试中断.

## 同步退款

当管理员调用 `syncPaymentRefund` 时, 客户端应从选中行同时传入 `refundRequestNo` 和 `expectedId`. 两个字段在 GraphQL `SyncPaymentRefundRequest` 中均为 `String!`. 升级后从宿主 Schema 重新生成客户端.

若记录 ID 与请求号在当前租户下对应的退款不一致, 则[处理器](src/Core/Handlers/PaymentHandler.cs)应在返回结果或请求渠道前拒绝同步. 后台任务按原号对账仍可直接使用 .NET `new SyncPaymentRefundRequest(refundRequestNo)`.

[关单和并发回归](../Geex.Tests/FeatureTests/Payments.Cancellation.Tests.cs) / [异常收款核实回归](../Geex.Tests/FeatureTests/Payments.Attempts.Tests.cs) / [原号恢复与到期处理](../Geex.Tests/FeatureTests/Payments.Recovery.Tests.cs) / [并发写入](../../docs/并发写入.md)
