# @geexcode/geex-extensions-payments

Headless Geex payments module aligned with `Geex.Extensions.Payments`.

**Note:** The payments backend module is not part of GeexCommon; enable `Geex.Extensions.Payments` in your host application before using this package.

## Confirming a payment

Use the current tenant for creation, lookup and synchronization. Match a payment by `requestNo` and keep the returned `id` and `clientSn`. The V11 SDK takes both the refund number and the selected row ID in `syncPaymentRefund(row.refundRequestNo, row.id)`. Verify the returned payment reference (`clientSn`) before updating the row. The server checks `expectedId` before it calls the provider.

When the result is `Failed`, keep the form and the original request number visible. Generate a fresh number only when the operator explicitly starts another attempt. Reuse the original number and parameters after an unknown outcome. Show pending attempts as processing and route `ReviewRequired` to review. Report completion only for `Succeeded`. See [Angular submission handling](../geex-angular/README.md#saving-and-confirming-changes-in-1100).

## 业务订单

`PaymentItem.managedByOrder` 来自当前宿主. 当交易由业务订单管理时, 交易后台应提供查询/同步及待核实交易的确认入口. 经办人从业务订单办理收款和新退款. 更新服务端后再升级 SDK 并重新生成操作类型. 查询时需选择 `managedByOrder`. 到期时先按原流水查单, 以渠道确认结果确定下一步.

## 退款并发与回读

先用 `loadPayment(clientSn)` 读取支付单, 核实流水/可退余额. `CreatePaymentRefundInput` 和后端 `CreatePaymentRefundRequest` 必须传回同次读取的 `revision`. 例如 `geex.payments.createPaymentRefund({ clientSn: payment.clientSn, revision: payment.revision, refundRequestNo, amount })`. 旧支付单尚未建版时查询返回空串, 按原值回传. 更换流水后重新核对. 收钱吧退款查单确认成功或失败均需匹配本次金额和原交易, 缺少凭据时保留在途占额. 首次提交收到明确拒绝时仍按失败结算.

不同退款请求号代表独立申请. 如果申请占额时支付单版本已变化, 或其他退款占用的额度导致余额不足, 则服务端在调用渠道前返回 HTTP 409. 即使余额能覆盖两笔申请, 旧版本的申请也需重新核对. 选择"刷新数据"后, 管理端调用 `geex.payments.loadPayment(clientSn)` 获取 `remainingRefundableAmount`. 当回读成功时, 页面保留支付流水号并清空退款金额. 暂不刷新或回读失败时保留原输入.

同租户同号同参数的申请沿用原退款单. 当渠道结果未知时, 使用原号核实状态. 查单和通知并发时只结算一次. 若外层工作单元已经修改支付单, 则应先提交该事务再用未消费的请求号申请退款.

## 开发期检查

当 `createPaymentRefund` 返回后, 通过 `paymentRefund` 回读退款状态. 若渠道回执尚未到达, 分开核对本地保存与 `syncPaymentRefund` 的结果. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/payments) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
