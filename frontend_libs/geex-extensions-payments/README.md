# @geexcode/geex-extensions-payments

Headless Geex payments module aligned with `Geex.Extensions.Payments`.

**Note:** The payments backend module is not part of GeexCommon; enable `Geex.Extensions.Payments` in your host application before using this package.

## Confirming a payment

Use the current tenant for creation, lookup and synchronization. Match a payment by `requestNo` and keep the returned `id` and `clientSn`. The V11 SDK takes both the refund number and the selected row ID in `syncPaymentRefund(row.refundRequestNo, row.id)`. Verify the returned payment reference (`clientSn`) before updating the row. The server checks `expectedId` before it calls the provider.

When the result is `Failed`, keep the form and the original request number visible. Generate a fresh number only when the operator explicitly starts another attempt. Reuse the original number and parameters after an unknown outcome. Show pending attempts as processing and route `ReviewRequired` to review. Report completion only for `Succeeded`. See [Angular submission handling](../geex-angular/README.md#saving-and-confirming-changes-in-1100).

## 开发期检查

当 `createPaymentRefund` 返回后, 通过 `paymentRefund` 回读退款状态. 若渠道回执尚未到达, 分开核对本地保存与 `syncPaymentRefund` 的结果. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/payments) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
