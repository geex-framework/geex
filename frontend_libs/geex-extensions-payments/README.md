# @geexcode/geex-extensions-payments

Headless Geex payments module aligned with `Geex.Extensions.Payments`.

**Note:** The payments backend module is not part of GeexCommon; enable `Geex.Extensions.Payments` in your host application before using this package.

## Confirming a payment

Use the returned `payment.id` and `payment.clientSn` to open checkout. The creation response confirms a payment record. Show payment success after a status check for that payment returns `Succeeded`. A failed synchronization keeps checkout open. Match refund responses by `refundRequestNo`. See [Angular submission handling](../geex-angular/README.md#saving-and-confirming-changes-in-1100).

## 开发期检查

当 `createPaymentRefund` 返回后, 通过 `paymentRefund` 回读退款状态. 若渠道回执尚未到达, 分开核对本地保存与 `syncPaymentRefund` 的结果. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/payments) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
