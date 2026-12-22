# Geex.Extensions.Payments 支付结果与退款接入

本模块维护支付单/退款单和渠道状态. 业务模块维护业务订单/权益/账本, 并通过事务内的事件和预留接口协调本地记账. 商户的真实收款和退款仍需在对应环境联调.

## 支付金额与状态

- 金额参数以元为单位. [CnyAmount](src/Abstractions/CnyAmount.cs) 仅接受可以精确换算成正整数分的金额. 微信使用 32 位有符号整数上限, 收钱吧换算使用 64 位有符号整数上限.
- 当渠道明确确认收款时, 业务模块应按原业务单/金额/租户处理幂等入账. 支付通知/同步查单/超时关单都可能先得到确认结果.
- 当入账前微信报告 [`REFUND`](https://pay.wechatpay.cn/doc/v3/merchant/4012791891) 时, 模块应发布 `PaymentRefundReportedEvent`. `PaymentStatusEnum.RefundReported` 表示已经转入退款流程, 完成时间和退款结果需按退款单另行核实. 业务模块应停止发放权益和展示付款码. 已确认收款的订单沿用业务退款流程.

## 渠道和业务模块如何协作

1. 业务模块按 [IPaymentRefundPolicy](src/Abstractions/IPaymentRefundPolicy.cs) 校验退款入口. 涉及权益的申请通过 `CreatePaymentRefundRequest.Reservation` 传递服务端预留操作. 业务标识和预留操作不接受客户端传入.
2. [IPaymentProvider.PrepareRefund](src/Abstractions/IPaymentProvider.cs) 用于在本地预留前完成配置/金额/请求构造检查. 默认实现包裹原 `RefundAsync`, 保留既有渠道的发送方式. 微信请求按本次商户配置签名, 通知地址使用不带参数的 HTTPS 地址.
3. [PaymentHandler](src/Core/Handlers/PaymentHandler.cs) 在独立事务内保存原退款单号/可退金额占用/业务预留. 事务提交后才发送请求. 若渠道明确拒绝受理, 则模块应在同一事务中释放占用和业务预留. 对超时/限频/结果未知的申请保留原号等待核实.
4. [SyncPaymentRefundRequest](src/Abstractions/Requests/SyncPaymentRefundRequest.cs) 默认只查单. 业务跟进作业先核对原业务单与预留, 符合条件时提供 `ResumeReservation`. 支持原号重试的渠道需提供稳定的 `PaymentRefundSubmission.Fingerprint`. 仅当渠道明确确认原号不存在时, 查询结果才可携带对应的 `MissingSubmissionFingerprint`.
5. 当查询指纹和再次准备的请求指纹均匹配原预留, 且原退款仍待提交并达到重试时间时, 取得本轮发送资格的作业才可重投原申请. 普通查询错误/未验签的缺单结果/历史记录缺少指纹均不会触发重发. 微信使用商户号及原始请求体计算指纹. 参见[退款注意事项](https://pay.wechatpay.cn/doc/v3/merchant/4054257701)和[按商户退款号查询](https://pay.wechatpay.cn/doc/v3/merchant/4013071041).
6. 若收到重复成功通知, 则业务模块应只确认一次原退款. 微信申请应答只用于判断受理, 退款结果由查询或通知确认. 异常和已关闭的退款保留原号并交业务核对.

## 验证

[微信渠道测试](../Geex.Tests/FeatureTests/WechatPaymentFixes.Tests.cs) 和 [金额及报文测试](../Geex.Tests/FeatureTests/WechatPayCrypto.Tests.cs) 使用测试配置. 应用侧需额外验证业务预留回滚/通知乱序/查单恢复及账本余额.
