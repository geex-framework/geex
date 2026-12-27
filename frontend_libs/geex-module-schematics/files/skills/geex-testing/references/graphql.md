# Geex GraphQL 请求与断言

优先复用测试项目的客户端和 `PostGqlRequest` 等扩展. 读实际重载, 确认端点/变量序列化/返回结构/`ignoreError` 的作用. 有些实现只对 HTTP 状态调用 `EnsureSuccessStatusCode`, 即使 HTTP 200 仍可能带有 `errors`.

- 为待测的普通用户和对照身份分别创建客户端, 通过项目的测试登录流程建立身份. 检查租户和主体, 区分初始数据准备者和实际发起动作的人. 需要匿名时使用独立的无登录状态客户端.
- 采用真实 Schema 的变量类型与操作名. 确认同一请求在获准身份下确实可执行. 按 HTTP 状态/GraphQL 错误路径与代码/业务载荷分别断言. 对代理或认证中间件直接返回的 HTTP 拒绝, 按实际状态及内容类型处理.
- 允许路径显式断言返回的 ID/版本或字段. 对合法空结果断言 `null` 或空列表. 失败路径检查拒绝原因, 再从新请求确认记录/历史/关联效果未变化. 订阅先确认连接就绪, 再触发操作并核对业务标识, 最后取消并释放连接.

- 验证代管设置时, 用具备设置编辑权限的普通宿主账号按目标编码读/写/重新进入/恢复继承. 对照无权限宿主和其他租户. 保留旧版本重试, 核对冲突后个人值和目标覆盖未被误写.
- 验证关联条件时, 用超过一页的候选数据, 至少包含一条只在后页匹配的记录. 比较只取 `totalCount` 与取明细时的总数, 并检查分页顺序和重复关联.

## 示例断言

下例使用 .NET 和 xUnit, 接收现有 `HttpClient` 得到的响应. 示例针对 HTTP 200/单个根字段/只预期一项错误的操作. `responseKey` 使用响应中的字段名或别名. `RequireDataAsync` 返回字段值, 调用方继续断言业务结果. `RequireDeniedAsync` 的预期代码从目标宿主契约取得. 嵌套字段改为比较完整路径, 包括列表下标, 并校验允许返回的部分数据.

```csharp
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace GraphQLChecks;

public static class OperationResult
{
    public static async Task<JsonElement> RequireDataAsync(
        HttpResponseMessage response, string responseKey)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        if (root.TryGetProperty("errors", out var errors))
            Assert.Empty(errors.EnumerateArray());
        return root.GetProperty("data").GetProperty(responseKey).Clone();
    }

    public static async Task RequireDeniedAsync(
        HttpResponseMessage response, string responseKey, string expectedCode)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        var error = Assert.Single(root.GetProperty("errors").EnumerateArray());
        var field = Assert.Single(error.GetProperty("path").EnumerateArray());
        Assert.Equal(responseKey, field.GetString());
        Assert.Equal(expectedCode, error.GetProperty("extensions").GetProperty("code").GetString());
        var data = root.GetProperty("data");
        if (data.ValueKind != JsonValueKind.Null)
            Assert.Equal(JsonValueKind.Null, data.GetProperty(responseKey).ValueKind);
    }
}
```

当拒绝发生在执行前时, 响应可能没有 `data` 或字段路径, 应单列验证请求级错误. 多个根字段并存时还需检查其他字段是否按契约返回. 避免把语法错误/变量类型错误或无效夹具当作业务拒绝.
