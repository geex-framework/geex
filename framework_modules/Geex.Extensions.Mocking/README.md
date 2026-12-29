# Geex.Extensions.Mocking

Runtime mocking for business external dependencies (WeChat, SMS, Payments, ExternalTenantSync).

## Enable

1. Reference the project and add `[DependsOn(typeof(MockingModule))]`.
2. Set environment variable `MockingModuleOptions__Enabled=true` and restart.

When disabled, the module does not register GraphQL types, decorators, or endpoints.

When enabled, the module registers the payment enums exposed by its mock transactions and refunds. A host using only SMS can generate its GraphQL client without adding `PaymentsModule`. Query `mockingCapabilities` to find the available channels.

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

## 清理模拟短信

在短信列表按完整手机号查询, 全选筛选结果或勾选部分记录, 核对数量后确认删除. 自定义客户端将按手机号清空的调用改为先用 `mockSmsMessages(phoneNumber: ...)` 读取记录, 再把选中的 ID 传给 `deleteMockSmsMessages(ids: ...)`. 当同一号码在选择后收到新短信时, 删除操作应保留这条新短信.

## 管理操作的审阅版本

升级到 v11 时, 从 `mockRules` 和 `mockWechatProfiles` 查询同一份记录的 `id` 与 `revision`. 管理操作沿用超级管理员身份.

| GraphQL 操作 | `request` 类型 | 提交内容 |
| --- | --- | --- |
| `editMockRule` | `EditMockRuleRequest!` | 原 ID/版本和完整规则 |
| `setMockRuleEnabled` | `SetMockRuleEnabledRequest!` | 原 ID/版本和目标 `enabled` |
| `editMockWechatProfile` | `EditMockWechatProfileRequest!` | 原 ID/版本和完整档案 |
| `deleteMockRule` / `deleteMockWechatProfile` | `RevisionTargetInput!` | 原 ID/版本 |

两个删除操作共用 [RevisionTarget](../Geex.Abstractions/src/RevisionTarget.cs). .NET 调用方用 `new RevisionTarget(row.Id, row.Revision)` 替换原删除请求. 直接调用实体启停方法时使用 `row.SetEnabled(enabled, revision)`. [编辑和启停请求](src/Abstractions/Requests/MockingRequests.cs)的 `Id` 和 `Revision` 均为必填项.

若记录在审阅后已变化, 则服务端应拒绝旧版本写入. 收到 `Conflict` 后重新读取并确认操作. 保存后继续编辑时应先回读已提交的版本. 存量记录缺少版本或版本为 BSON null 时返回空串, 调用方应原样提交空串. 首次实际修改时由工作单元写入新版本, 无需批量回填. 写入依赖支持事务的 MongoDB 部署. 参见[并发写入](../../docs/并发写入.md)和[回归用例](../Geex.Tests/FeatureTests/Mocking.Transactions.Tests.cs).

## 模拟支付

当待支付票据到期时, `mockPaymentTransaction` 应立即返回 `Closed`. 该查询只计算当前展示状态. 若确认失败, 则收银台应重新查询票据, 仅在仍可支付时允许重试. 正式支付单通过下方同步操作更新.

默认模拟渠道独立保存支付票据/退款回执. 若业务调用方放弃工作单元, 则同号重试仍能回读原交易和收银台地址. 在收银台确认后调用 `syncPayment` 同步支付结果. 规则返回自定义结果时, 以规则提供的凭证为准.

## 开发期检查

当 `Throw` 规则的 `response` 为字符串时, 模拟渠道应使用原文作为异常消息. 例如 `"交易结果尚未确认."`. 当模拟短信发送失败时, 短信回执的 `errorMessage` 应记录规则配置的消息. 结构化响应保留 JSON 格式.

当 `mockingCapabilities` 返回可用渠道时, 用 `mockSmsMessages` 核对模拟发送记录. 模拟执行结果只代表本地渠道. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/mocking) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
