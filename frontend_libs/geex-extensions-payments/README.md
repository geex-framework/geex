# @geexcode/geex-extensions-payments

Headless Geex payments module aligned with `Geex.Extensions.Payments`.

**Note:** The payments backend module is not part of GeexCommon; enable `Geex.Extensions.Payments` in your host application before using this package.

## Confirming a payment

Use the returned `payment.id` and `payment.clientSn` to open checkout. The creation response confirms a payment record. Show payment success after a status check for that payment returns `Succeeded`. A failed synchronization keeps checkout open. Match refund responses by `refundRequestNo`. See [Angular submission handling](../geex-angular/README.md#saving-and-confirming-changes-in-1100).
