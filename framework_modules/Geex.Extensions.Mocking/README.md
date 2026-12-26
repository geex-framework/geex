# Geex.Extensions.Mocking

Runtime mocking for business external dependencies (WeChat, SMS, Payments, ExternalTenantSync).

## Enable

1. Reference the project and add `[DependsOn(typeof(MockingModule))]`.
2. Set environment variable `MockingModuleOptions__Enabled=true` and restart.

When disabled, the module does not register GraphQL types, decorators, or endpoints.

## Frontend

Install `@geexcode/geex-extensions-mocking`, call `provideGeexMocking()` after `provideWechatAuth()`, and lazy-load `mockingRoutes` at `/mocking`.

## Security

When enabled, the login screen can discover `mockingCapabilities` and start `createMockWechatAuthorization` before sign-in. The authorization and checkout pages use their own tokens for the [public operations](https://docs.geexcode.com/docs/main/advanced/extensions/authorization#default-access).

- Management GraphQL APIs require authenticated SuperAdmin (`sub == 000000000000000000000001`).
- No additional permissions are introduced.
- WeChat authorize and payment checkout use opaque short-lived tokens.

## Pages

- `/mocking` management home
- `/mocking/wechat` mock profiles
- `/mocking/sms` SMS inbox
- `/mocking/wechat/authorize/{token}` public confirm page
- `/mocking/payments/{token}` public checkout page

## 模拟支付

默认模拟渠道独立保存支付票据/退款回执. 若业务调用方放弃工作单元, 则同号重试仍能回读原交易和收银台地址. 在收银台确认后调用 `syncPayment` 同步支付结果. 规则返回自定义结果时, 以规则提供的凭证为准.

## 开发期检查

当 `Throw` 规则的 `response` 为字符串时, 模拟渠道应使用原文作为异常消息. 例如 `"交易结果尚未确认."`. 当模拟短信发送失败时, 短信回执的 `errorMessage` 应记录规则配置的消息. 结构化响应保留 JSON 格式.

当 `mockingCapabilities` 返回可用渠道时, 用 `mockSmsMessages` 核对模拟发送记录. 模拟执行结果只代表本地渠道. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/mocking) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
