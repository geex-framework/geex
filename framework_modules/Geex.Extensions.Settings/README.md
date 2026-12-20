# 设置

[SettingDefinition](src/Abstractions/SettingDefinition.cs) 定义配置键/作用域/默认值和取值规则. [ISettingService](src/Abstractions/ISettingService.cs) 是业务模块的读写入口.

## 读取与写入

1. 调用 `GetSetting(definition)` 获取当前生效值. 在定义允许的范围内, 个人值优先于租户值, 租户值优先于全局值, 未找到覆盖时使用定义的默认值. `GetGlobalSettings` / `GetTenantSettings` / `GetUserSettings` 按指定层列出设置.
2. 根据要修改的层选择 `scope` 和 `scopedKey`. 宿主写全局时使用空键. 租户写本租户时可省略租户编码. 宿主代管租户时须指定目标租户并具备相应权限. 个人设置使用用户 ID.
3. 调用 `SetAsync` 提交完整的 JSON 值. 使用返回的 `ISetting.Value` 获取规范化结果. 直接使用工作单元时, 在业务操作完成后调用 `SaveChanges`.

```csharp
var settings = work.GetSettingService()!;
var current = await settings.GetSetting(definition);
var saved = await settings.SetAsync(definition, SettingScopeEnumeration.Tenant, tenantCode, value);
await work.SaveChanges();
```

GraphQL 使用 `editSetting(request)`. 省略 `value` 会被拒绝. JSON 对象/数组/布尔值直接传入, 形似 JSON 的字符串保持为字符串. 对允许空值的设置, 显式 `null` 表示覆盖值. 同时支持全局和租户的设置可用 `restoreTenantSettingInheritance` 删除租户覆盖并恢复继承.

## 自定义设置定义

在所属模块重写 `ValidateAndNormalizeAsync`. 方法接收候选值/当前作用域的服务提供程序/取消令牌, 返回要保存的完整 JSON 值.

- 若输入不合法, 则定义应抛出 `BusinessException(GeexExceptionType.ValidationFailed, message: ...)`.
- 当输入需要规范化时, 定义应返回规范化结果. 示例见[审批分类](../Geex.Extensions.ApprovalFlows/src/ApprovalFlowSettings.cs).
- 当输入只需校验时, 定义应在校验成功后返回原值. 示例见[收藏配置](../Geex.Extensions.Favorites/src/FavoritesSettings.cs).
- 当需要异步查询依赖时, 定义应使用传入的服务提供程序和取消令牌. 定义实例在请求间共享, 每次调用的状态留在方法内.

[SettingHandler](src/Core/Handlers/SettingHandler.cs) 解析已注册的定义/目标层和覆盖记录. [Setting](src/Core/Setting.cs) 在创建和修改时调用定义. 创建校验成功后, 工作单元才跟踪新记录. 若修改失败, 则实体保留修改前的值. 默认值和数据库记录的读取不会调用写入校验.

## 升级

- 将 `override Task ValidateAsync(...)` 改为 `override Task<JsonNode?> ValidateAndNormalizeAsync(...)`, 保留原参数并返回要保存的值. 重新编译自定义设置模块及宿主.
- 将 `new Setting(...)` / `Setting.SetValue(...)` 迁移到 `ISettingService.SetAsync(...)`. `Value` 和 `DefaultValue` 返回独立快照. 编辑快照后需显式提交.
- 存储键和 MongoDB 文档结构保持不变. 对收紧取值规则的设置, 升级前逐层核查存量数据. 参见[审批配置](../Geex.Extensions.ApprovalFlows/README.md#审批配置).

## 验证

按[测试宿主隔离要求](../AGENTS.md#运行有状态测试前)准备独立数据源. 默认工厂覆盖 [SettingsConsistencyTests](../Geex.Tests/FeatureTests/Settings.Consistency.Tests.cs) 和 [ApprovalSettingTests](../Geex.Tests/FeatureTests/ApprovalSetting.Tests.cs). 在独立进程中运行审批工厂的 [FavoritesTests](../Geex.Tests/FeatureTests/Favorites.Tests.cs).
