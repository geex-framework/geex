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

单项 `GetSetting(definition, scope, key)` 从指定层起向下查找. 指定作用域的列表只读该层并补齐定义的默认值. 交互式修改用 `GetSettingsRequest` 同时读取值和目标版本. 调用 `SetAsync` 或 `RestoreTenantInheritanceAsync` 时, 将对应版本传给 `expectedRevision`. 上面的直接写入示例适用于程序主动设置值. 若以前按位置传入取消令牌, 则改用 `cancellationToken:` 命名参数.

### 管理端读写

`settings` 和 `GetSettingsRequest` 返回 `ManagedSetting`. 将旧筛选类型 `ISettingFilterInput` 换为 `ManagedSettingFilterInput`, 更新查询后重新生成客户端.

```graphql
query SettingForEdit($name: SettingDefinition!, $tenantCode: String) {
  settings(request: { settingDefinitions: [$name], tenantCode: $tenantCode }) {
    items { name scope scopedKey value valueFormat isSet writeTarget { scope scopedKey revision } restoreRevision }
  }
}
```

1. 在目标租户或宿主读取. `scope` 标识当前值的来源. `isSet: false` 表示可首次配置, 此时运行时 `activeSettings` 中没有该项. `isSet: true` 且 `value: null` 表示显式空值.
2. 将 `writeTarget` 中的 `scope` / `scopedKey` / `revision` 连同 `name` / `value` 提交到 `editSetting(request)`. 若没有 `writeTarget`, 则通用管理页应只读显示该项. 省略 `value` 会被拒绝. JSON 对象/数组/布尔值直接传入, 形似 JSON 的字符串保持为字符串.
3. 当 `restoreRevision` 非空时, 管理端可调用 `restoreTenantSettingInheritance(name, tenantCode, revision)` 删除该租户覆盖. 将 `restoreRevision` 作为 `revision` 传入. 即使当前显示个人值, 此版本也只代表租户覆盖.

当保存后仍停留在编辑页并再次修改或恢复继承时, 页面应先跳过缓存回读同名设置. 以首次保存返回的规范化值为准, 核对值格式/来源层/写入层及其键. 首次创建覆盖时, 原继承记录的 ID 可以变化. 当内容和目标一致时, 页面应采用已提交的非空版本. 若内容或目标已变化, 则页面应保留本次输入并提示重新核对. 若回读失败, 则页面应停止写入, 再次操作时重读. 重复保存未修改的覆盖值不消耗这次检查.

在[设置编辑页](../../frontend_libs/geex-module-schematics/files/extensions/settings/pages/setting-edit.page.ts)先保存或重置未提交的输入, 再选择"恢复继承全局". 当接口返回 `true` 时, 编辑页应立即停用旧表单. 若从列表打开, 则编辑页应同时通知来源列表刷新. 若最新设置读取失败, 则编辑页应显示"刷新"入口. 当用户点击"刷新"时, 编辑页应仅重新查询详情. 重新加载成功后, 可按最新生效值和允许的作用域继续编辑.

### 宿主代管租户

在"租户配置"中选择目标行的"代管设置". 安装了设置页面并具备 `SettingsPermission.Edit` 的宿主管理员可从这里进入 `/settings/tenant/<tenantCode>`. 每个租户分别打开页签. 保持宿主登录上下文, 列表/详情/冲突刷新/保存后回读均传入相同的 `request.tenantCode`.

- 省略 `tenantCode` 时, 沿用当前上下文. 指定非空编码后, 查询只返回允许租户配置的可见定义, 忽略操作者个人值. 租户账号只能指定本租户.
- 代管页省略 `scope` 以显示继承结果. 只需目标层时可传 `scope: Tenant`. 若传入其他作用域, 则查询应拒绝请求.
- 即使显示全局值, 编辑也要提交租户 `writeTarget`. 恢复继承时传同一 `tenantCode` 与本次读取的 `restoreRevision`. 若版本冲突, 则先刷新目标租户的详情, 再决定是否提交.
- 当宿主保存或删除租户覆盖并提交时, 框架应向宿主和目标租户分别发送设置变更提示. 提示只用于触发回读. 同一提交内同一主题和类型合并通知. 回滚或版本冲突不会发出提示.

### 应用菜单

管理端按 `ManagedSetting.valueFormat` 选择编辑方式. `Text` 保留文本原文, `Json` 解析 JSON, 字符串在编辑/重置和保存后均以带引号的 JSON 字面量回显 (例如 `"true"` 与 `true` 分别表示字符串和布尔值), `JsonArray` 要求数组或显式 `null`. `AppAppMenu` 为全局 `JsonArray`. 示例 `[{"text":"系统设置","group":false,"link":"/settings"}]`. 当保存非空菜单后重新登录时, 管理端应加载配置的入口. 当保存 `[]` 或 `null` 后重新登录时, 管理端应恢复默认菜单. 若旧值是文本, 则首次点击保存只显示转换预览. 核对后再次保存才会按原版本提交. 变更输入后需重新预览.

在新建设置定义时通过构造参数 `valueFormat` 指定格式. 未指定时, 无默认值或字符串默认值采用 `Text`, 其他非空默认值采用 `Json`. 若首次配置结构化值且没有默认值, 则定义应显式选择格式. 格式元数据指导客户端解析, 业务校验由定义的 `ValidateAndNormalizeAsync` 完成.

在使用 `AppAppMenu` 的宿主, 先用上面的 `SettingForEdit` 查询全局值和版本. 筛选历史错型时, 在实际设置集合执行 `db.Setting.find({Name:"AppAppMenu", Scope:"Global", $expr:{$not:[{$in:[{$type:"$Value"},["array","null","missing"]]}]}}, {_id:1,Revision:1})`. 逐项在编辑页面核对转换结果. 若值为非法 JSON 或错误结构, 则编辑页应保留草稿供修正. [菜单校验](../Geex.Common/src/AdminMenuSetting.cs)逐层要求显示名 `text` 或语言键 `i18n`, 并提供 `link` / `externalLink` / 数组 `children` 之一. 当顶层是可点击入口时, 显式设置 `group: false`.

### 并发首次写入

所有设置变更均使用 `IRevisioned`, 需要支持事务的 MongoDB. 若关闭事务, 则工作单元应在写入前拒绝修改. 存量记录无需回填版本. 读取时没有版本的记录用其唯一 ID 标识, 修改时生成新版本.

客户端应将版本视为不透明字符串. 空串表示目标层没有覆盖. 当租户首次覆盖时, 全局值变化不影响本次写入. 若目标层已发生变化, 则服务应拒绝旧版本. 每次保存后重新查询最新版本.

[设置存储](src/Core/Setting.Convention.cs)按 `Scope + ScopedKey + Name` 建立全量唯一索引. 每个作用域键下的同名设置最多有一条覆盖记录, 包括值为 `null` 的记录. 同名设置可以同时有全局/租户/个人覆盖.

当两个工作单元都在首次提交前创建同一覆盖时, 数据库只接受其中一次提交. `SetAsync` 返回时仍可能尚未写入数据库.

- GraphQL 由外层统一保存. 若仅发生此冲突, 则接口返回 HTTP 409 和 `errors[].extensions.code = "Conflict"`. 刷新该层设置, 核对已提交的值后再决定是否重新提交.
- 当设置页收到 `Conflict` 时, 页面应调用 `mutation.confirmRefresh()` 提示核对最新值. 若操作人暂不刷新或回读失败, 则页面应保留草稿和独立刷新入口. 在确认并成功回读前, 页面应停用保存和恢复继承. 回读成功后使用最新值和写入层重建表单, 由操作人核对后重新编辑.
- 直接使用工作单元时, 在 `SaveChanges` 处理重复键或事务写冲突. 显式事务由事务所有者负责最终提交. 失败后换新工作单元回读, 避免自动覆盖先提交的值.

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
- 对收紧取值规则的设置, 升级前逐层核查存量数据. 参见[审批配置](../Geex.Extensions.ApprovalFlows/README.md#审批配置).

### 覆盖记录升级检查

框架在[初始化实体映射](../Geex.Abstractions/src/GeexCoreModule.cs)时[创建索引](../Geex.Abstractions/src/BsonConfig.cs), 早于[自动业务迁移](../Geex.Abstractions/src/GeexModule.cs). 若已有重复键, 则 MongoDB 拒绝创建唯一索引, 宿主启动失败.

1. 升级窗口内暂停所有实例对设置的写入. 在每个目标数据库执行以下只读检查. 索引覆盖整个集合, 包括已停用定义的历史记录.

```javascript
db.Setting.find({ $or: [
  { Scope: "Global", ScopedKey: { $ne: null } },
  { Scope: { $in: ["Tenant", "User"] }, ScopedKey: { $not: /\S/ } }
] }, { Scope: 1, ScopedKey: 1, Name: 1 })

db.Setting.aggregate([
  { $group: {
    _id: { Scope: "$Scope", ScopedKey: { $ifNull: ["$ScopedKey", null] }, Name: "$Name" },
    count: { $sum: 1 }, ids: { $push: "$_id" }
  } },
  { $match: { count: { $gt: 1 } } }
])
```

2. 全局键使用 `null`, 缺失字段与 `null` 按同一键处理. 空串是不同的索引键. 核对全局异常键的实际归属以及租户编码/用户 ID. 先按修正后的键核对可能合并的记录, 再由配置负责人根据业务内容确认保留值. 显式空值也可能有效. 完成修正后重跑两项检查, 预期均无结果.
3. 启动候选宿主. 用 `db.Setting.getIndexes()` 确认 `Scope_1_ScopedKey_1_Name_1` 为 `unique: true`, 无稀疏或部分过滤条件, 再恢复写入.
4. 旧库的 `Scope_hashed` / `ScopedKey_hashed` / `Name_hashed` 会保留. 结合实际查询计划和自定义调用评估后, 由数据库维护者移除不再需要的索引.

## 验证

按[测试宿主隔离要求](../AGENTS.md#运行有状态测试前)准备独立数据源. 默认工厂的 [SettingsConsistencyTests](../Geex.Tests/FeatureTests/Settings.Consistency.Tests.cs) 覆盖三层并发首次保存/不同键隔离/恢复继承后再写入. [ApprovalSettingTests](../Geex.Tests/FeatureTests/ApprovalSetting.Tests.cs) 覆盖通用和审批专用写入. 在独立进程中运行审批工厂的 [FavoritesTests](../Geex.Tests/FeatureTests/Favorites.Tests.cs), 核对 `editSetting` 冲突响应/已提交的覆盖值和显式重试.
