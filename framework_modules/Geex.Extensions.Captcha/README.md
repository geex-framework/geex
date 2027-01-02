# Geex.Extensions.Captcha

宿主启用 `CaptchaModule`, 通过 Redis 保存短期凭据. 短信复用 Messaging 的发送器. 测试环境可设置 `MessagingModuleOptions.UseVirtualSms`, 通过虚拟收件箱读取短信.

## 认证场景

内置入口 [generateCaptcha](src/Gql/CaptchaMutation.cs) 接收 [SendCaptchaRequest](src/Abstractions/Requests/SendCaptchaRequest.cs). `PasswordLogin` 使用账号和图片. `PasswordReset`/`Register`/`RegisterAndLinkLogin` 使用手机号和短信. 找回密码还绑定账号和会话版本. 客户端把 `captchaKey`/`captchaCode` 随对应业务请求一起提交. 旧的单独验证调用迁到业务操作内的 `RequireCaptchaAsync`.

密码登录是否要求图片码由设置 `AuthenticationRequirePasswordLoginCaptcha` 决定. 该设置允许全局和租户两层, 默认 `false`. 登录页在认证前查询匿名接口 `passwordLoginCaptchaRequired`, 按当前租户生效值决定是否显示验证码组件. 登录页和已有账号关联页将生成的查询文档作为第三个参数传入 `PasswordLoginCaptcha`. 当密码登录或关联失败时, 两页应调用 `reload()` 清除旧输入并重新读取策略. 在查询期间, 两页应等待结果再允许提交. 若查询失败, 则两页应要求图片码. 当图片码关闭时, 两页应停止请求图片并隐藏输入框. 此时登录请求应省略 `captchaKey` 和 `captchaCode`. 在设置页将该值改为 `true` 后, 需装配本模块. 旧的 `AuthenticationModuleOptions.RequirePasswordLoginCaptcha` 不再生效.

## 业务自定义用途

业务模块依赖 `CaptchaModule`, 引入 `Geex.Extensions.Authentication`/`Geex.Extensions.Captcha`/`Geex.Extensions.Captcha.Abstractions`. 按操作声明稳定的用途, 在模块的 `ConfigureServices` 中注册对应渠道. 每个宿主独立注册. 保留内置认证用途, 重名注册会报错.

```csharp
public static class OrderCaptchas
{
    public static readonly CaptchaPurpose Confirm = CaptchaPurpose.FromValue("ConfirmOrder");
    public static readonly CaptchaPurpose Export = CaptchaPurpose.FromValue("ExportOrders");
}

// ConfigureServices
context.Services.AddCaptchaPurpose(OrderCaptchas.Confirm, CaptchaProvider.Sms);
context.Services.AddCaptchaPurpose(OrderCaptchas.Export, CaptchaProvider.Image);
```

签发和办理分别校验调用权限, 在当前租户可见范围内读取订单和操作人的已验证手机号. 由服务端决定目标, 避免让客户端指定接收人. 例如确认操作绑定订单版本/操作人/号码. 两次请求用同一函数生成目标.

```csharp
static string ConfirmationTarget(string id, string revision, string userId, string phone) =>
    System.Text.Json.JsonSerializer.Serialize(new { id, revision, userId, phone });

// 申请短信
var subject = ConfirmationTarget(order.Id, order.Revision, userId, phone);
var challenge = await work.SendCaptchaAsync(OrderCaptchas.Confirm, subject, phone, cancellationToken);
return challenge.Key;
```

```csharp
// 确认订单
order.RequireRevision(request.Revision);
var subject = ConfirmationTarget(order.Id, order.Revision, userId, phone);
await work.RequireCaptchaAsync(OrderCaptchas.Confirm, subject,
    request.CaptchaKey, request.CaptchaCode, cancellationToken);
order.Confirm();
```

图片用途省略 `phone`, 例如 `await work.SendCaptchaAsync(OrderCaptchas.Export, userId, cancellationToken: cancellationToken)`. 业务 GraphQL 字段可直接返回 `Geex.Extensions.Captcha.Core.Captcha` 并选择 `key`/`imageBase64`. 自定义接口只返回展示和提交所需的信息, 验证码明文留在服务端. 匿名 `generateCaptcha` 只接受内置认证请求.

验证码有效期为 5 分钟. 默认同租户同手机号跨用途共用 60 秒发送间隔(锁 TTL 与文案同为 60 秒, 发送失败释放占位); `BypassValidation=true` 或 `EnableSmsCooldown=false`(宿主自带防刷或关闭防刷回退原生路径时使用)时不占冷却锁. 错误的租户/用途/目标或输入不消耗凭证. 核销成功后凭证立即失效, 即使后续保存失败也要重新获取.

[用途声明和签发入口](src/Abstractions/BusinessCaptcha.cs) / [发送及消费](src/Core/Handlers/CaptchaHandler.cs) / [回归用例](../Geex.Tests/FeatureTests/Captcha.Api.Tests.cs)
