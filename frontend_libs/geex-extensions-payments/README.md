# @geexcode/geex-extensions-payments

Headless Geex payments module aligned with `Geex.Extensions.Payments`.

**Note:** The payments backend module is not part of GeexCommon; enable `Geex.Extensions.Payments` in your host application before using this package.

## Confirming a payment

Use the current tenant for creation, lookup and synchronization. Match a payment by `requestNo` and keep the returned `id` and `clientSn`. The V11 SDK takes both the refund number and the selected row ID in `syncPaymentRefund(row.refundRequestNo, row.id)`. Verify the returned payment reference (`clientSn`) before updating the row. The server checks `expectedId` before it calls the provider.

When the result is `Failed`, keep the form and the original request number visible. Generate a fresh number only when the operator explicitly starts another attempt. Reuse the original number and parameters after an unknown outcome. Show pending attempts as processing and route `ReviewRequired` to review. Report completion only for `Succeeded`. See [Angular submission handling](../geex-angular/README.md#saving-and-confirming-changes-in-1100).

## 独立收款和退款的恢复

[管理端示例](../geex-module-schematics/files/extensions/payments/pages/payments-list.page.ts)的[请求记录](../geex-module-schematics/files/extensions/payments/pages/payment-attempts.ts)仅用于找回同一笔申请. 交易状态以本租户服务端台账和渠道核实结果为准.

1. 新申请先在同源浏览器保存租户/操作人/类型/请求号/金额. 收款另存主题和可选业务号, 退款另存原流水和已核对的 `revision`. 不保存付款人授权码或二维码. 保存失败时停止提交. 支持 Web Locks 的浏览器会串行登记同一身份同类申请.
2. 若响应丢失, 则重新进入创建窗口时页面应只读显示原申请. 选择"按原号核实并继续"会用相同参数调用创建接口. 已登记的记录直接回读, 未登记的请求可以首次提交. "另办一笔独立申请"保留未决记录, 另起空白草稿. 多笔未决时可按原号选择. 跨浏览器/设备或清除站点数据后, 经办人须先核对交易台账.
3. 已登记的未决记录通过 `syncPayment(clientSn)` 或 `syncPaymentRefund(refundRequestNo, id)` 核实. 服务端可能恢复确认未送达的原申请. 未知状态继续保留原号和占额. 若余额发生冲突, 则退款页应在成功重读后等待经办人重新填写金额.

### 找回收款码

支付列表需要 `channel`/`expireAt`/`managedByOrder`. 自定义列表和测试数据需同步选择或提供这些字段. `codeUrl` 只从创建回执/单笔查询/同步获取. 对未到期的独立 `Precreate` 收款, 创建窗口直接显示二维码. 关窗后可用"查看收款码"调用 `loadPayment(clientSn)`, 按 ID/流水/请求号/金额和收款资格核对后展示. `DataChangeClientNotify` 提示重读, 到期和已结单时撤下入口. 关闭窗口只刷新列表, 关单需要单独确认.

当收银员连续查看不同支付单时, 收款窗应只展示最后选中的支付单. 同一支付单读取期间的重复点击共用本次查询. 旧查询返回空结果或失败时, 页面应忽略旧回包.

### 人工确认待核实支付与关闭/撤销独立支付

旧版只传流水号的调用需迁移到 `confirmPaymentReview(row.clientSn, row.revision)` / `closePayment(row.clientSn, row.revision)` / `revokePayment(row.clientSn, row.revision)`. 从操作人确认的同一行取得两个值. 旧记录尚未建版时按查询返回的空串提交. GraphQL 人工确认使用 `confirmPaymentReview(request: ConfirmPaymentReviewRequest!)`. 三种请求的 `revision` 均为 `String!`. 管理员同步退款时, `SyncPaymentRefundRequest.expectedId` 也为 `String!`.

使用公共列表的 `reviewedOperation` 保存操作人确认的版本. 当服务端返回 HTTP 409 时, 列表应提示重新核对. 当操作人同意刷新时, 列表应重新读取交易, 等待操作人再次选择和确认. 若渠道结果未明, 则经办人应先用 `syncPayment(row.clientSn)` 核实原交易.

## 业务订单

`PaymentItem.managedByOrder` 来自当前宿主. 当交易由业务订单管理时, 交易后台应提供查询/同步及待核实交易的确认入口. 经办人从业务订单办理收款和新退款. 更新服务端后再升级 SDK 并重新生成操作类型. 查询时需选择 `managedByOrder`. 到期时先按原流水查单, 以渠道确认结果确定下一步.

若唯一的 `VALIDATION_ERROR` 携带与本次申请号完全一致的 `extensions.unregisteredRequestNo`, 则页面应移除这一条未登记申请, 保留输入并为更正后的申请分配新号. 服务端只在新收款登记或新退款占额前明确拒绝渠道金额时返回该标记. 错误文本/普通校验失败/超时均不能证明申请未登记.

当预下单到期且派发记录证明从未领取并且没有渠道凭证时, 核实操作应关闭原单, 释放受管订单供重新收款. 已领取或缺少派发证据的单据仍需核实渠道状态. 同号同参数回读以已提交结果为准. 若工作单元中的未提交修改基于过时版本, 则先处理冲突, 再用原号核实.

## 退款并发与回读

先用 `loadPayment(clientSn)` 读取支付单, 核实流水/可退余额. `CreatePaymentRefundInput` 和后端 `CreatePaymentRefundRequest` 必须传回同次读取的 `revision`. 例如 `geex.payments.createPaymentRefund({ clientSn: payment.clientSn, revision: payment.revision, refundRequestNo, amount })`. 旧支付单尚未建版时查询返回空串, 按原值回传. 更换流水后重新核对. 收钱吧退款查单确认成功或失败均需匹配本次金额和原交易, 缺少凭据时保留在途占额. 当首次提交收到明确拒绝且未附交易数据时, 服务端应按失败结算. 若回执中的本次退款金额 `settlement_amount` 与申请不符, 则服务端应保留占额. 经办人可按原号查单核实.

不同退款请求号代表独立申请. 如果申请占额时支付单版本已变化, 或其他退款占用的额度导致余额不足, 则服务端在调用渠道前返回 HTTP 409. 即使余额能覆盖两笔申请, 旧版本的申请也需重新核对. 选择"刷新数据"后, 管理端调用 `geex.payments.loadPayment(clientSn)` 获取 `remainingRefundableAmount`. 当回读成功时, 页面保留支付流水号并清空退款金额. 暂不刷新或回读失败时保留原输入.

同租户同号同参数的申请沿用原退款单. 当渠道结果未知时, 使用原号核实状态. 查单和通知并发时只结算一次. 若外层工作单元已经修改支付单, 则应先提交该事务再用未消费的请求号申请退款.

## 开发期检查

启用虚拟渠道的 `VirtualTransactionSimulateCallbacks` 和后台任务后, 通过支付模块的创建和退款入口发起交易. 当预支付或退款结果独立提交时, 保存该结果的工作单元应按 `VirtualTransactionCallbackDelaySeconds` 调度模拟回执. 外层请求后续失败不会取消已调度的任务. 单独调用渠道适配器只生成渠道结果.

当 `createPaymentRefund` 返回后, 通过 `paymentRefund` 回读退款状态. 若渠道回执尚未到达, 分开核对本地保存与 `syncPaymentRefund` 的结果. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/payments) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
