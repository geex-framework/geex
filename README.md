# [Geex](https://docs.geexcode.com/)
![star](https://gitcode.com/geexcode/geex/star/badge.svg)
[![publish](https://github.com/geex-framework/geex/actions/workflows/publish.yml/badge.svg)](https://github.com/geex-framework/geex/actions/workflows/publish.yml)

Geex 是一个模块化、业务友好、以绝佳开发体验为终极目标的全栈应用框架，采用 DDD（领域驱动设计）和 ActiveEntity 模式，专为构建高性能、可扩展、全功能的企业级 SaaS 应用而设计。

## 🏗️ 核心特性

- **🔧 ActiveEntity 模式**&nbsp;: &nbsp;&nbsp;&nbsp;业务逻辑内聚在实体中, 减少样板代码, 加速开发
- **📦 模块化架构**&nbsp;: &nbsp;&nbsp;&nbsp;清晰的模块边界和依赖管理, 模块可零改动升格为微服务
- **🔗 GraphQL API**&nbsp;: &nbsp;&nbsp;&nbsp;基于 Hot Chocolate 的现代化 API, 减少前后端沟通成本
- **📊 MongoDB 集成**&nbsp;: &nbsp;&nbsp;&nbsp;灵活且高性能的 NoSQL 数据存储, 支持事务、读写分离
- **🔐 身份认证授权**&nbsp;: &nbsp;&nbsp;&nbsp;基于枚举的 RBAC 权限管理系统, 支持字段级的权限控制
- **🌐 多租户支持**&nbsp;: &nbsp;&nbsp;&nbsp;租户级的数据隔离, 自动、无感的租户数据过滤
- **🚀 代码生成器**&nbsp;: &nbsp;&nbsp;&nbsp;一键生成全栈、前端、后端、模块代码， 无需繁琐的项目初始化流程
- **🐳 容器化部署**&nbsp;: &nbsp;&nbsp;&nbsp;Traefik + ELK 完整基础设施一键部署, 通过域名快速挂载, 初级开发也能快速上手
- **🔑 开发时HTTPS支持**&nbsp;: &nbsp;&nbsp;&nbsp;基于域名的本地 HTTPS 开发调试, 抹平各环境间的鸿沟

## 🌍 技术栈

| 前端技术栈         | 后端技术栈            |
| :----------------- | :-------------------- |
| Angular 20         | .NET 10               |
| NG-ALAIN 脚手架    | Hot Chocolate GraphQL |
| NG-ZORRO UI 组件库 | MongoDB + Redis       |

## 入门指南

在已部署 v11 的 Geex.Schematics 服务中, 向 `/graphql` 提交以下操作, 生成包含库存模块和商品实体的完整项目.

```graphql
mutation CreateInventoryProject {
  generateTemplate(
    template: solution
    args: { orgName: "Acme", moduleName: "Inventory", entityName: "Product" }
  ) {
    fileName
    url
  }
}
```

用响应中的 `data.generateTemplate.url` 在 5 分钟内下载 `acme.zip`. 解压后在项目根目录运行 `pnpm dlx @geexcode/geex-module-schematics@11.0.2 init`. 组织名用于域名和代码标识符, 可用 `Acme` 或 `acme-shop`. 若返回 `TemplateNameConflict`, 根据 `errors[].extensions.field` 修改对应名称后重试.

已有项目在 `client/admin/ClientApp` 中用 [`geex add`](frontend_libs/geex-module-schematics/README.md#source-modules) 安装内置模块, 用 [`geex generate`](frontend_libs/geex-module-schematics/README.md#生成业务模块和追加字段) 按业务契约生成前后端代码.

详细教程请参考我们的[🔗官方文档](https://docs.geexcode.com/), 或者观看我们的[🔗视频教程](https://www.bilibili.com/video/BV1QF4m1u7iB/)

## Geex 项目技能

v11 完整项目模板随仓库提供后端/数据访问/GraphQL/授权/管理端页面/测试 6 项技能. Codex 从 `.agents/skills/` 发现技能, 按根 `AGENTS.md` 中的任务分工选用. 现有项目可从管理端目录执行 `pnpm exec geex skills init`. 升级时使用 [技能检查与同步](frontend_libs/geex-module-schematics/README.md#geex-skills).

## 项目检查与诊断

在应用的 `client/admin/ClientApp` 中执行 [`pnpm exec geex doctor` 和 `pnpm exec geex check`](frontend_libs/geex-module-schematics/README.md#project-commands). 前者核对开发环境和 API 就绪状态, 后者检查依赖/模块/旧版文件和强类型客户端. 遇到 `migration.obsolete` 时先按[升级检查](frontend_libs/geex-module-schematics/README.md#geex-110-migration-and-checks)迁移调用方. 当更新契约时, 用 `pnpm exec geex check --write` 同步生成物. 加 `--json` 即可在自动化检查中读取同一结果.

### 查询和工作单元

在 Development 中启用 Logging 的 GraphQL Tracing 后, 按操作名和 traceId 查找 `Geex.Data` (事件 3101). `query` 记录 MongoDB 读命令/批量加载计划和是否停用跟踪. `unitOfWork` 区分保存结果/作用域/写命令/数据库确认的提交与中止. 操作携带 `@noLog` 时跳过本次诊断. [字段说明](https://docs.geexcode.com/docs/main/advanced/extensions/logging#operation-diagnostics)

## 11.0.2 升级说明

1. 将 Geex 的 NuGet / npm 包统一升级到 `11.0.2`. 如果项目曾为 11.0.1 单独应用 ST 固定列补丁, 删除该补丁和对应的安装及镜像复制配置, 重新生成锁文件. 启用[框架主题](frontend_libs/geex-angular/styles/tables.less)后, 只有被固定列遮住的滚动区域显示投影.
2. 按[页签图标](frontend_libs/geex-angular/README.md#页签图标)更新布局的 `titleRender`. 将 `tabs.icon(item)` 拆成标题前的 `tabs.prefixIcon(item)` 和标题后的 `tabs.suffixIcon(item)`. 移除标准路由的 `data.pageIcon`. 自定义图标按业务入口或页面类型配置 `data.prefixIcon` 或 `data.suffixIcon`.
3. 在 `client/admin/ClientApp` 运行 `pnpm exec geex skills sync --dry-run`, 核对后运行 `pnpm exec geex skills sync` 和 `pnpm exec geex skills check --json`. 使用 [Geex CLI](frontend_libs/geex-module-schematics/README.md) 的 `geex check` 检查应用并重建前后端.

## 11.0.1 升级说明

将 Geex 的 NuGet 和 npm 包一起升级到 `11.0.1`. 已复制页面的项目请同步[角色列表](frontend_libs/geex-module-schematics/files/extensions/identity/pages/role/list.page.ts)的按 ID 补查, 并核对以下调用变化.

- 重新编译使用 [`uow.Create(...)`](framework_modules/Geex.Analyzer/src/SourceGenerator/IUnitOfWorkCreateMethodGenerator.cs) 的模块. 生成代码按调用处选中的签名直接构造实体并传入当前工作单元. 可省略的参数沿用声明的默认值. 需要选择派生类型重载时, 请用该类型传参. 生成入口适用于公开/非抽象/非泛型的顶层 `Geex.Storage.Entity<T>` 子类, 构造函数须公开且末参为 `Geex.IUnitOfWork`. 有 `required` 成员时, 由构造函数完成初始化并标注 `[SetsRequiredMembers]`, 或使用对象初始化器直接创建.
- 自定义审计策略改用[字段或类型配置](framework_modules/Geex.Extensions.AuditLogs/README.md). 直接修改 `AuditLogsTypeInterceptor` 静态名单的代码需要迁移.
- 实体方法需要作用域内其他服务参与写入时, 用 [`RequireTracked()`](framework_modules/Geex.Abstractions/src/Storage/Entity.cs) 确认作用域工作单元跟踪的是同一实例. 关联写入完全由指定工作单元负责时, 用 `RequireTracked(work)` 核对该工作单元和实体实例. 例如 [`Message.DistributeAsync`](framework_modules/Geex.Extensions.Messaging/src/Core/Entities/Message.cs) 支持显式创建的 `GeexDbContext`. 请在同一上下文中创建或跟踪正文并保存, 不要通过 `AsNoTracking()` 副本投递.
- 依赖支付回调的业务应按[支付与退款回执](framework_modules/Geex.Extensions.Payments/README.md#支付与退款回执)迁移到结算事件. 重试退款时保持原业务申请标识.
- 普通新增采用默认重投保护, 业务编号不影响此判断. 已独立核对原请求的操作应显式传递 `RECONCILED_CREATE`. 升级时同步更新 Angular 和支付 SDK, 并将[审批发起页](frontend_libs/geex-module-schematics/files/extensions/approval-flows/components/start-flow/start-flow.component.ts)的调用迁入已安装的页面.
- 首次读取前需要事务时, 业务入口可用 [`work.DbContext.TryEnsureTransaction()`](framework_modules/Geex.MongoDB.Entities/README.md#automatic-transactions) 加入或开启自动事务. 当租户创建竞争已证实重码时, .NET 调用方可直接处理保存抛出的 `BusinessException`. GraphQL 仍返回 `VALIDATION_ERROR`. [保存扩展](framework_modules/Geex.MongoDB.Entities/src/Documentation/OptimisticConcurrency.md#保存扩展迁移).

## 11.0.0 破坏性变更

- 删除业务侧的 `createFor` 和草稿标识. GraphQL 操作改用 `this.mutation.run(document, variables, confirmed)`, SDK 回调改用 `this.mutation.run(execute, confirmed)`. 新增文件和消息时, 将 `execute` 收到的上下文传给 SDK. 标准编辑页和表单弹窗由框架管理草稿. [示例](frontend_libs/geex-angular/README.md#saving-and-confirming-changes-in-1100).
- `firstOrDefault`/`lastOrDefault`/`singleOrDefault` 无默认值时可能返回 `undefined`. 请判空后读取属性, 或传入显式默认值. 已移除没有运行时实现的 `toDictionary` 声明. 多级排序请使用 `orderBy` 后接 `thenBy` 或 `thenByDescending`, 并使用返回的新数组.
- 已移除空扩展方法 `HotChocolateTypesExtension.ConfigEntity<T>()`. 升级已有项目时, 直接删除 GraphQL 实体配置中的 `descriptor.ConfigEntity()` 调用并重新编译, 无需替代调用.
- GraphQL 列表继续使用标准 `filter`. 移除 `WhereWithPostFilter` 和旧 `GeexQueryablePostFilterProvider` 注册. 在 `UseFiltering<T>` 中用 `Field` 声明存储字段和[ORM 可翻译的计算属性](framework_modules/Geex.MongoDB.Entities/README.md#computed-properties). 实体项目引用同版 `Geex.Analyzer` 后重新编译. 对需要读取候选对象的属性显式使用 `PostFilterField`. 当后置候选数超过 `GeexCoreModuleOptions.MaxPostFilterCandidates` (默认 1000) 时, 服务端返回 `POST_FILTER_LIMIT_EXCEEDED`. 排序单独用 `UseSorting<T>` 声明. 详见[列表筛选和迁移指南](docs/GraphQL列表筛选.md).
- 从新宿主重新生成客户端. 审批实例的 `canEdit`/`canEditForm` 和组织的 `parentOrgCode` 支持后置筛选. 消息 `time`/支付 `remainingRefundableAmount`/模板订单 `submittable`/`canEdit`/`canRequestRefund` 支持数据库筛选. 流程实例的节点/干系人/关联对象及模板的发起人导航只供读取, 模板自身存储的节点仍可过滤. 角色成员/执行历史/消息收件人/内容/元数据及租户扩展 JSON 不作为通用筛选条件. 审计变量和结果不参与排序. 需要跨集合检索时, 在分页前按获准范围解析关联 ID.
- [设置定义](framework_modules/Geex.Extensions.Settings/README.md#升级)改用 `ValidateAndNormalizeAsync` 返回可保存的值. 设置详情新增 `valueFormat`. 重新生成客户端并按[应用菜单](framework_modules/Geex.Extensions.Settings/README.md#应用菜单)核对历史值. 直接创建或修改 `Setting` 的调用方请改用 `ISettingService.SetAsync` 并重新编译. 启动前按[覆盖记录升级检查](framework_modules/Geex.Extensions.Settings/README.md#覆盖记录升级检查)处理重复键, 核查[审批配置](framework_modules/Geex.Extensions.ApprovalFlows/README.md#审批配置)的全局值和租户覆盖. 并发首次保存发生冲突时, 请在收到 HTTP 409 后刷新设置再决定是否重试.
- 后端业务接口默认要求认证. [v11 默认访问规则及匿名清单](https://docs.geexcode.com/docs/main/advanced/extensions/authorization#default-access)适用于 GraphQL 根字段和 ASP.NET Core 端点. 对登录/注册等公开入口逐项使用 `.AllowAnonymous()`. 原有具名权限和数据范围校验继续生效. 自定义注册改用 `services.AddCasbinAuthorization()`.
- 登录后再加载 `activeSettings` / `usersCache` / `rolesCache` / `orgsCache`. 登录前的 `checkTenant` 返回 `TenantCheckResult`, 只提供 `code` / `name` / `isEnabled`. 更新选择集并按宿主 Schema 重新生成客户端. 本次访问规则变更无需迁移存量数据.
- 租户过滤对全部身份生效. 宿主只匹配空租户数据. Superadmin 使用同一登录入口, 登录时不要求账号归属与所选租户相同. 切换时先退出, 在登录页选定目标租户再登录. `currentUser` 返回登录身份, `users` 和 `usersCache` 返回当前租户的用户. 宿主请求使用 `__tenant=` 指定空租户. 反向代理需保留 HTTP 请求和 WebSocket 握手的空查询值. 对已认证的普通账号, 服务端仍以登录身份确定租户.
- `fixUserOrg` 由 Superadmin 在目标租户内执行. 宿主和租户的普通用户采用相同的组织成员规则. 发起审批需使用当前租户的成员账号.
- [组织改码或移动](framework_modules/Geex.Extensions.Identity/src/Core/Entities/Org.cs)返回时, 当前工作单元内本租户成员的 `OrgCodes` 和业务实体的 `OrgCode` 已随子树更新, 由外层统一保存. 例如将 A 改为 B 后, 可直接新建 `B.child` 继承成员. 若同一工作单元又新建 A, 则分配给新 A 的记录在保存后仍属于新 A. 原来重写 `UserHandler.Handle(OrgCodeChangedEvent, CancellationToken)` 的项目需移除该重写并重新编译. 如需响应组织改码, 单独实现 `IEventHandler<OrgCodeChangedEvent>`. 成员变化的订阅使用 `UserOrgChangedEvent`.
- [Identity](framework_modules/Geex.Extensions.Identity/src/IdentityModule.cs) 自动发现已加载模块中实现 [IOrgFilteredEntity](framework_modules/Geex.Extensions.Identity/src/Abstractions/IOrgFilteredEntity.cs) 的具体实体. 下游实体需实现 `ITenantFilteredEntity`, 提供可读写的 `string? OrgCode { get; set; }` 并重新编译. 改码时, Identity 按组织所属租户和各节点原编码精确匹配已保存及本次待保存的引用. 自定义 `OrgCodeChangedEvent` 订阅方可按需处理通知, 由 Identity 统一迁移引用.
- 组织改码和移动需要数据库事务支持. 若匹配的业务实体缺少租户契约或无法写入目标编码, 则改码操作会立即失败并回滚. 调用方应在新工作单元中重试. 删除组织按子树当前编码检查成员和业务引用, 包括经办人不可见的历史流程和模板. 若存在引用或无法确定匹配引用的租户, 则删除会被拒绝. 已失效的历史引用需按租户和实际组织归属另行核对修正.
- 用户创建/编辑和 `assignOrgs` 分配项将输入 `orgCodes` 改为 `organizations`, 每项为选择时的 [OrganizationReference](framework_modules/Geex.Extensions.Identity/src/Abstractions/Requests/OrganizationReference.cs) (`id` / `code`). `changeOrganizationMembers` 的 `organization` 为单项. 若本租户的原组织已改码或原编码已对应其他组织, 则服务端应返回 409 `SelectionChanged`. 按[并发写入约定](docs/并发写入.md)刷新后重新选择. 输出和存量成员的 `orgCodes` 保持不变.
- [用户交接项](framework_modules/Geex.Extensions.Identity/src/Abstractions/IUserHandoverCheck.cs)中, 内置待审批项的 `label` 改为 `pendingApprovals`. 升级自定义页面时, 用 `I18N.Identity.user.handoverLabels.get(item.label, item.label)` 显示当前语言的名称, 未收录的业务标签沿用原文.
- 直接发起审批或维护模板时, 将输入 `orgCode` 改为 `organization: { id, code }`. 套用模板时, 传入已查看模板的 ID 和版本, 由服务端确定模板归属. 管理端用 `<app-org-tree-select mode="reference">` 选择单个组织. 列表按编码多选时使用默认模式. 详见[创建流程实例](framework_modules/Geex.Extensions.ApprovalFlows/README.md#创建流程实例).
- XLSX 表头和编码列保持不变. 调用 `previewUserImport` 时使用 [PreviewUserImportRequest](framework_modules/Geex.Extensions.Identity/src/Abstractions/Requests/ImportUsersRequest.cs). 引用组织或角色的调用方应先预检, 再将返回的 `references.organizations` / `references.roles` 中的 ID 和编码连同原 `rows` 提交给 `importUsers`. 若缺少引用或编码已换对象, 则确认操作应逐行报错并拒绝整批写入.
- `tenantPermissionOptions` 同时返回编辑目标的 `tenantName` 和权限版本. `editTenant` 至少提供 `name` / `permissionLimit` 中一项. 省略字段保留, 显式传 `null` 拒绝. 权限版本过期返回 `Conflict`, 管理端提示刷新重填.
- 自定义 `IAuthRole` 和 `IAuthUser` 应实现 `IRevisioned`, 映射字符串 `Revision`. [跟踪写入](framework_modules/Geex.MongoDB.Entities/src/Documentation/OptimisticConcurrency.md)需要 MongoDB 事务. 旧数据无需回填. 同一主体并发替换授权时, 请在收到冲突提示后重读授权再操作.
- 调用 `changeOrganizationMembers` 时, 传入选择时的 `organization: { id, code }` / 非空 `userIds` 和明确的 `add`. `true` 表示加入, `false` 表示移除. 升级时为 [ChangeOrganizationMembersRequest](framework_modules/Geex.Extensions.Identity/src/Abstractions/Requests/ChangeOrganizationMembersRequest.cs) 显式设置 `UserIds` 和 `Add`, 并按新 Schema 重新生成客户端. 若省略操作或成员集合, 则 GraphQL 应拒绝请求.
- 组织弹窗通过 `success(saved)` 返回服务端确认的组织. 当父页收到保存结果时, 父页应重读当前列表并调用 `geex.identity.refreshAfterOrgSave(saved)`. 若提交推送已同步相同 ID/编码/名称的组织和成员, 则缓存应复用该结果. 若刷新失败, 则重试入口应仅刷新缓存.
- 组织单条和批量删除使用相同的[删除范围查询](framework_modules/Geex.Extensions.Identity/src/Gql/OrgQuery.cs). 先用 `orgDeletionScope(ids)` 取得含全部下级的 ID 集合, 展示实际数量. 用户确认后调用 `deleteOrg(targets, expectedIds)` 传回所选根的 ID/版本和已确认的完整集合. 若成员或引用阻止删除, 请先处理关联关系. 若范围变化, 则服务端返回 409. 刷新后重新选择并确认. 组织编辑成功后清空跨页选择.
- 组织新增持久化字段 `Revision`, 存量记录首次更新时取得版本. 组织新增成员/下级与改码/移动共用组织 ID 和版本检查. 升级后重新编译调用 `RequireOrganizationReference(OrganizationReference)` 的程序集. 当操作人指定组织时, 在赋值前调用 `uow.RequireOrganizationReference(selected, entity.OrgCode)` 校验所选组织的 ID 和编码. 新建时省略第二个参数. 归属不变时保留组织版本. 当业务从已核实的模板取得非空组织编码并新增归属时, 在同一工作单元中调用 `uow.RequireOrganizationReference(orgCode)`, 再写入 `OrgCode`. 遇到冲突后请重新查询原组织, 核对 ID, 避免用复用的旧编码重试. 若中间层编码缺失, 则新建或改码形成下级时, 框架应同时校验最近已存在祖先的版本. 显式选择移动目标时仍需提供真实父组织.
- 审批通过改用 `approveApprovalFlowNode(request: $request)`, 节点表单随审批在同一事务提交. 审批通过/驳回/转交/关闭/结束流程/编辑配置/单独保存表单均须回传已审阅的流程 `revision`. 驳回/转交/关闭/`finishApprovalFlow` 和两个表单保存操作新增必填参数 `revision: String!`. 通过 `rejectTargetNodeIds` 获取当前可重办的节点. 将 `markNodeAsViewed` 迁移到 `markApprovalFlowNodeViewed`, 标记后重读详情. 升级时同步[操作文档和调用方式](framework_modules/Geex.Extensions.ApprovalFlows/README.md#提交节点表单), 重新生成客户端. 使用 .NET [从模板创建流程](framework_modules/Geex.Extensions.ApprovalFlows/README.md#创建流程实例)时, 若模板缺少默认审批人, 请改用 `uow.Create(request)` 补齐后发起. 审批模板按租户和可见组织过滤, 无组织的模板在本租户共享. 模板项目的示例订单与交易按租户隔离. 升级前按实际归属为存量租户模板和业务订单补齐 `TenantCode`, 核对关联人员/流程/交易. 空租户编码归宿主.

- 从当前工作单元用 `uow.GetEnforcer()` 或在同一作用域注入 [IRbacEnforcer](framework_modules/Geex.Extensions.Authorization/src/Abstractions/IRbacEnforcer.cs). 迁移直接依赖 `TransactionalRoleAssignments` / `RbacEnforcer` 的代码和自定义实现时, 使用该接口. 单例服务需在业务作用域中解析它. `GetEnforcer()` 要求已注册授权服务.
- 原 `SetPermissionsAsync` 改用 `await uow.Request(new AuthorizeRequest { ... })`. 当替换用户或角色的直接授权时, 调用方应将审阅时 `ReadUserGrants(userId)` 或 `ReadRoleGrants(roleId)` 返回的 `Revision` 传给必填的 `PermissionRevision`. 自定义 `IRbacEnforcer` 应为这两个入口返回 `DirectGrantSnapshot`, 包含当前工作单元内的直接授权清单和版本.
- 当提交的直接授权与原始规则集合相同时, [授权服务](framework_modules/Geex.Extensions.Authorization/src/Core/Casbin/RbacEnforcer.cs)应在校验审阅版本和可分配范围后保留目标与租户的版本. 当通配规则改为当前可用的具体权限时, 即使两者展开结果相同, 服务端也应按授权变更处理.
- 用户权限详情改为 [userPermissionDetails](frontend_libs/geex-module-schematics/files/extensions/identity/graphql/role.operations.gql) 的 `items` 和 `permissionRevision`. 升级时将原有明细字段移到 `items` 下, 按宿主 Schema 重新生成客户端. 当替换用户权限时, 客户端应以 `direct` 为真的条目作为原直接授权, 将本次审阅的 `permissionRevision` 原样传给 `authorize.request.permissionRevision`. 若主体版本/归属/直接授权或可分配范围已变化, 则服务端应返回 409. 重新读取并核对后再提交.
- 用户成员关系通过 `user.AssignRoles(...)` 整体替换, 迁移 `AddRolesForUserAsync` 时先合并已有 `RoleIds`. 自定义用户实体调用同步的 `SetRoles` 替换策略关系. 这些写入由外层 `SaveChanges` 保存. 显式事务还需由所有者提交. `CasbinRule` 格式不变. `SetRoles` 接收真实的用户 ID 和同租户的角色 ID. 若任一角色无效, 则整组替换失败. 升级前请核对历史 `g` 关系, 按当前成员归属重新分配. 只有从用户直接指向本租户启用角色的已提交关系才参与鉴权和登录声明.
- 角色详情和复制读取本工作单元最新的直接授权, 包括尚未保存的清空. 复制需要复制和授权权限, 新建另需创建权限. 将 `fromRoleCode` 迁移到源角色列表行的 `source: { id, revision }`. 先用 [roleCopyPreview](frontend_libs/geex-module-schematics/files/extensions/identity/graphql/role.operations.gql) 查询该源和 `toRoleCode`. 新建时省略 `targetPermissionRevision`, 名称缺省或为 `null` 时使用源名称加 `_Copy`. 若目标已存在, 则页面应在确认授权影响后向 `copyRole` 回传 `permissions.permissionRevision` 作为 `targetPermissionRevision`, 只替换目标授权. 若目标被占用/删除或版本已失效, 则调用方应重新核对后再提交. 升级时同步角色页面和操作文档, 从宿主 Schema 重新生成客户端.
- .NET 调用方将 `CopyRoleRequest.New(...)` 改为 `await uow.Request(new CopyRoleRequest { Source = new(sourceId, sourceRevision), ToRoleCode = code, TargetPermissionRevision = reviewedGrantRevision })`. 新建时传 `null`. 覆盖时使用预览阶段 `uow.GetEnforcer().ReadRoleGrants(targetId).Revision` 返回的版本. `GetRolesForUser` / `GetUsersForRole` 查看当前分配, 含停用角色. 登录声明用 `GetEnabledRolesForUser`. 原 `GetImplicitPermissionsForUser` 的生效权限查询改用 `GetPermissions`. 鉴权/生效权限和声明在提交后更新, 刷新由框架负责.
- `CasbinMongoAdapter` 与策略模型由授权模块内部管理. 迁移时移除手工调用 `Reload` / `ReloadUserRoles` 的代码. 存量主体为 `*` 的策略不再生效, 升级前请核对需要保留的权限并通过角色或用户分配. 超级管理员的判定方式不变. 用户权限详情移除 `global` 字段. 字段通配符 `*` 仅覆盖同一模块和操作类型的字段. 升级前按模块复核依赖通配符的授权. 对其他模块需要的权限, 请显式分配.
- 用 `uow.Create(new CreateUserRequest { ... })` 创建用户, 用 `IUser.EditAsync` 编辑用户, 用 `IUser.AssignRoles` / `IUser.AssignOrgs` 替换角色或组织. 编辑用户/分配角色或组织/调用 `RevokeSessionsAsync` 或 `DeleteAsync` 时, 调用方应使用当前工作单元创建或跟踪的用户实例. 若使用 `AsNoTracking()` 副本, 则实体应在登记关联变更前拒绝操作. 当调用方按已审阅的 `Id` 重新查询用户时, 调用方应先用 `user.RequireRevision(reviewedId, reviewedRevision)` 核对原审阅版本. 用户编辑页使用 `editUser`. 独立整组分配使用 `assignRoles` / `assignOrgs`. 组织侧增减成员使用 `changeOrganizationMembers`. 移除 `UserRoleChangeRequest`. `IUser` 和 `User` 的 `RoleIds` / `OrgCodes` 为 `IReadOnlyList<string>`. 将原来的直接改集合或 `AddOrg` 调用改为 `user.AssignOrgs(user.OrgCodes.Append(code))`, 清空传 `[]`. 实体按用户租户校验关系, BSON 数组和 GraphQL 列表形状不变. 新增子组织会继承父组织的成员, 已有组织不回填. 同批导入按层级处理, 按输入顺序返回. 手机号/邮箱使用同租户部分唯一索引, 升级前完成[联系方式和消息投递升级检查](#联系方式和消息投递升级检查).
- [组织管理](frontend_libs/geex-module-schematics/files/extensions/identity/pages/org/list.page.ts)通过弹窗的回车或保存按钮提交一次. 服务端确认后弹窗关闭, 列表刷新并同步组织和用户缓存. 若出现缓存提示, 点击"重新刷新缓存"即可更新选择器数据. 已安装模块需同步弹窗/列表及中英文词典.
- 用户/角色/组织/消息正文通过 `revision` 暴露持久化版本. 编辑时回传原版本. 独立分配角色改用 `assignRoles` 请求的用户 `targets`. 独立分配组织在每个 `UserOrgMapItemInput` 中提交 `revision`. .NET 调用方同步传 `Revision`, 如 `UpdateOrgRequest.New(org.Id, org.Revision, name: "研发")`. 存量记录首次发生受保护的写入时生成版本, 无需手工回填. 当用户新增角色或组织关系时, 工作单元应在同一事务内检查所选角色或组织的版本. 当保存前恢复到原清单时, 工作单元应保留关联版本. 当消息新增投递时, 工作单元应在同一事务内检查正文版本. 若并发删除导致冲突, 则调用方应在新工作单元内重新读取并确认目标.
- 移动组织时, 将 `moveOrg` 原来的 `newParentOrgCode` 改为 `newParent: { id, code }`, 并在请求中提交源组织的 `id` 和 `revision`. 移到根级显式传 `newParent: null`. 若省略目标, 则服务端应拒绝移动. .NET 使用 `org.MoveToParent(new MoveOrgRequest(org.Id, org.Revision, new OrganizationReference(parent.Id, parent.Code)))`. 移到根级时最后一个参数使用 `new Optional<OrganizationReference?>(null)`. 选择失效后重新加载组织树并重新选择.
- 调用 `setRoleDefault` 时, 回传目标 `roleId`/`revision` 和角色列表同时查询的租户 `defaultRoleRevision`. 创建默认角色或编辑 `isDefault` 时同样回传默认选择的版本. 角色授权另用 `permissionRevision`.
- [转移组织成员](framework_modules/Geex.Extensions.Identity/src/Abstractions/Requests/TransferOrganizationMembersRequest.cs)时, 预览和确认均应提交原选择的 `sourceOrgId`/`sourceOrgCode` 和 `targetOrgId`/`targetOrgCode`. 调用 `previewOrganizationMemberTransfer` 时, 用 `userIds` 指定待转移成员. 调用 `transferOrganizationMembers` 时, 将预览返回的每个 `userId` 和 `revision` 作为 `{ id: userId, revision }` 放入 `members`. 若组织 ID 与编码不再匹配或成员版本已变化, 则服务端应以 409 拒绝整次确认. 操作人同意刷新后, 重新读取组织和候选成员, 重新选择并预览.
- 升级前先完成[身份与租户检查](#身份与租户升级检查)及[角色编码升级检查](#角色编码升级检查). 创建角色改用 `uow.Create`. 调用 `IRole.UpdateRole` / `IRole.MakeDefault` / `DeleteAsync` 时, 调用方应使用当前工作单元创建或跟踪的角色实例. 若使用 `AsNoTracking()` 副本, 则角色应在写入前拒绝操作. 编辑时, `UpdateRoleRequest` 应携带该角色原审阅的 `Id` 和 `Revision`. 若请求指向其他角色, 则实体应返回选择冲突. 管理端创建时可单独填写编码, 留空取名称. 列表和编辑页展示已存编码, 改名保留编码. 创建/编辑/复制新角色时, 角色名称和编码都必须包含非空白字符. 编辑时省略的字段保留原值. 存量数据不自动改写, 若名称或编码为空白, 请在下次保存时一并修正. 新增 `IRbacEnforcer.ReadRoleGrants` 提供当前工作单元内的角色直接授权和版本. 当替换已有角色的授权时, 客户端应将 `rolePermissionPreview.permissionRevision` 原样传给 `authorize` 或 `updateRole` 的 `request.permissionRevision`. 若预览后角色版本/原授权/可分配范围已变化, 则服务端应返回 409. 当操作人确认刷新后, 编辑页应重新读取角色和可分配权限. 重新编辑后再预览并确认. 新建角色和仅改名无需该字段. 当角色表单同时保存授权时, 在创建或编辑输入的 `allowedPermissions` 中提交权限, 省略表示保持原授权. 内置角色允许调整授权/成员/默认角色. 复制权限到现有角色需要复制与授权权限, 复制为新角色还需要创建权限.
- GraphQL 沿用 `createTenant`. 将 `allowedPermissions` 从 `initialization` 移至请求顶层. 使用 `uow.Create(CreateTenantRequest)` 创建含静态 `admin` 和 `user` 的租户, 同时初始化管理员和组织时使用 `uow.Request(new ProvisionTenantRequest(tenant, initialization))`. 创建租户及保存权限上限需要支持事务的 MongoDB. 自定义 `ITenant` 实现需提供 `IRevisioned.Revision` 和可空的 `string[]? PermissionLimit`. 未配置的存量租户保留 `null`, 空数组会关闭所有受控业务权限.
- 宿主通过 `tenantPermissionOptions` 读取[租户权限上限](https://docs.geexcode.com/docs/main/advanced/extensions/multi-tenant#permission-limit). 在 `editTenant` 的 `permissionLimit` 中提交版本和勾选项, 省略时保留原配置. 存量租户无需批量回填. 取消勾选将从所有用户和角色撤销权限, 重开时只追加给 `admin`. 已保存上限的租户需单独开放新增权限.
- [设置管理](framework_modules/Geex.Extensions.Settings/README.md#管理端读写)使用 `ManagedSetting` 区分生效值与写入层. 保存设置和审批配置时回传 `writeTarget.revision`, 恢复租户继承时回传 `restoreRevision`. 设置写入要求支持事务的 MongoDB. 存量记录无需回填版本.
- 角色编辑器通过 `roleAssignablePermissions` 读取可分配项. 模板与 Platform 已移除 `AppPermissions` 设置, 数据库旧值保留且不参与读取. 请按目标宿主 Schema 重新生成客户端.
- 将挂接时的实体校验迁移到 `SaveChanges`. 工作单元异步调用 `IEntity.Validate` 检查最终状态. 即时业务限制放在构造函数或实体方法中. 使用接口挂接实体时, 创建事件按 `Entity<T>` 的实体类型订阅.
- 用户/角色/审批模板删除改用所选行的 `targets: [RevisionTargetInput!]!`, 服务端通过 `uow.DeleteReviewedAsync<T>(targets)` 统一核对. 将 `DeleteUserRequest(id)` 改为 `await uow.DeleteReviewedAsync<User>([new(id, revision)])`. 领域内部按当前实例删除时调用 `DeleteAsync`, 仅需 ID 的批量入口采用 `IHasDeleteMutation<T>` 或 `uow.DeleteAsync<T>(ids)`. 若选择中有缺失或不可见记录, 则服务端应拒绝整批操作. 附件和审计日志删除统一传入 `ids`. 需要多文档原子性时使用支持事务的 MongoDB.
- 消息正文和投递均按 `TenantCode` 过滤. 空编码归宿主. 若历史记录实际属于业务租户, 则升级前应核实并补齐正文和投递的租户编码. 调用 `Message.DeleteAsync` 时会一并清理投递. 同一消息与收件人只保留一条投递. 升级前按[投递检查](#联系方式和消息投递升级检查)消歧. 并发首投沿用已提交的已读状态, 主动重发将原投递置为未读并更新 `Generation`. 编辑正文传 `{ id, revision }` 和变更字段. 发送/撤回投递/删除沿用管理列表原始 `messageId` 与 `revision`, .NET 的 `SendNotificationMessageRequest` 同样传 `Revision`. 创建后另行投递前先读取已提交版本. 若过期, 则服务端应拒绝操作. 刷新后重新核实正文和收件人.
- 用 [`sendMessage`](framework_modules/Geex.Extensions.Messaging/src/Gql/MessageMutation.cs) 人工发送时, 在 `toUserIds` 中传入正文所属租户的用户 ID. 若任一收件人在该租户中不存在, 则服务端应以 `409 Conflict` 拒绝整批发送. 收到 `reason` 为 `SelectionChanged` 且 `field` 为 `toUserIds` 的冲突后, 请刷新并重新选择收件人. 空数组 `[]` 不产生投递或广播. 撤回时仅提交已投递的收件人. 若任一目标缺失, 则消息模块应[拒绝整组撤回](docs/并发写入.md).
- 若项目通过 MediatX 拦截消息请求, 请按入口核对覆盖范围. GraphQL `sendMessage` 直接使用已核实的正文和收件人, 不分派 `SendNotificationMessageRequest`. `deleteMessageDistributions` 仅在名单恰好为本人一项时分派 `DeleteMessageDistributionsRequest`, 其余名单直接按[管理权限撤回](framework_modules/Geex.Extensions.Messaging/src/Core/MessageAccess.cs). 人工操作的额外校验请接入相应 GraphQL 字段, 操作审计可使用[审计模块](framework_modules/Geex.Extensions.AuditLogs/README.md). [审批等内部通知](framework_modules/Geex.Extensions.ApprovalFlows/src/Core/Entities/ApprovalFlowNotifications.cs)仍通过 `work.Request(new SendNotificationMessageRequest { ... })` 发送, 继续使用[消息请求处理器](framework_modules/Geex.Extensions.Messaging/src/Core/Handlers/MessageHandler.cs).
- `unreadMessages` / `readMessages` 返回 `ReceivedMessage`. 将 `time` 改为 `createdOn`. 有结构化正文的消息可继续读取 `content { _ }`, 纯文本消息的 `content` 为 `null`. 确认已读使用 `receipt { id generation }`. 自定义 .NET 投影在 `Meta` 后传入可空的 `Content`.
- 关闭或撤销独立支付时, 将 `ClosePaymentRequest` 和 `RevokePaymentRequest` 改为同时传入所审支付单的 `clientSn` 和 `revision`. 生成客户端后核对 [支付 SDK](frontend_libs/geex-extensions-payments/README.md). 渠道调用前的认领及结果分别独立提交. 若结果未明, 则调用方应先同步原支付单. 持久化说明见[支付模块](framework_modules/Geex.Extensions.Payments/README.md).
- [支付与退款](frontend_libs/geex-extensions-payments/README.md)的渠道明确拒绝返回 `Failed` 记录. 退款同步改用 `syncPaymentRefund(row.refundRequestNo, row.id)`, GraphQL 输入中的 `expectedId` 必填. 收到未知结果时沿用原号核实. 服务端在同一工作单元同步退款后, 同号同参数重试可读到本次同步结果. 若目标支付单有未提交变更, 则服务端应在占额前拒绝新退款申请. 调用方可在事务提交后用被拒绝的请求号重试. 显式事务需由最外层完成提交. 若不同号的申请竞争同一支付版本, 则后提交的申请返回 409, 不调用退款渠道. 重新查询可退余额后由操作人填写金额.
- [任务执行历史](framework_modules/Geex.Extensions.BackgroundJob/README.md#查询状态和执行历史)通过 `jobState` 的 `items.executionHistories` 查询.

- 自定义模块的选项类由 `GeexModuleOptions<TModule>` 改为继承 `GeexModuleOptions` 并提供公开无参构造. 在 `GeexModule<TModule, TModuleOptions>` 中指定选项类型, 通过 `BindSection` 指定配置节, 默认使用选项类型名. 将服务注册移入 `ConfigureModuleServices`, 自定义初始化钩子通过 `IsModuleEnabled` 判断是否执行. 备份定时开关迁移到 `BackupsModuleOptions.AutomaticEnabled`. [模块配置](https://docs.geexcode.com/docs/main/advanced/extensions/intro#module-activation)
- 当业务操作需要单独的验证码时, 在模块中[声明用途](framework_modules/Geex.Extensions.Captcha/README.md), 在授权入口签发并随业务请求一次性核销.
- 密码登录图片码改由设置 `AuthenticationRequirePasswordLoginCaptcha` 控制, 默认关闭. 登录页通过匿名查询 `passwordLoginCaptchaRequired` 读取当前租户生效值. 关闭时不显示验证码组件. 移除 `AuthenticationModuleOptions.RequirePasswordLoginCaptcha`. 模板和 Platform 升级后默认关闭, 需要图片码时在设置页开启. 从当前宿主重新生成客户端.
- 微信等外部登录的关联记录 [UserLogin](framework_modules/Geex.Extensions.Identity/src/Core/Entities/UserLogin.cs) 新增 `Revision`. 缺失版本按空串处理, 无需回填. 关联登录需要事务. 当另一请求先提交解绑或更新同一关联时, 在途登录应回滚, 请重新发起认证.
- 使用[实体审批](framework_modules/Geex.Extensions.ApprovalFlows/README.md#直接审批)时, 分别为上报/审批/撤回/反审批声明权限. 服务端通过工作单元办理, 在 `IDirectApprovalRule<T>` 中统一扩展 GraphQL 和服务端的业务校验. 客户端改用 `approveStatus` 和 `submittable`, 实体实现 `IRevisioned`, 四个操作统一回传选中行的 `targets: [RevisionTargetInput!]!` (`id` 和 `revision`). 发起关联版本化实体的流程时还需传 `associatedEntityRevision`. 按实际 Schema 重新生成客户端.
- [关联流程](framework_modules/Geex.Extensions.ApprovalFlows/README.md#业务集成)在状态转换后执行附加业务. 将外部派生类的 `OnApprove` 和 `OnClose` 改为 `protected override`, 通过流程节点办理审批和关闭.

- 管理端使用[标准页面布局](frontend_libs/geex-angular/README.md#standard-pages-in-v11). 将 `#headerExtra` 中的页面操作移入 `#headerAction`, 移除 `filtersInHeader`, 将 `toolbar` 按作用范围拆为 `selectedActions` 和 `tableActions`. 内置模块和新生成页面已使用这些入口. 已安装的宿主需同步更新布局和模板.
- [并发写入](docs/并发写入.md)在一次比较中处理刷新/保留/本次覆盖. 订阅 `onDataChange` 时选择 `eventId` 与字符串 `dataChangeType`. 页面声明 `changeTypes` 并按原权限读取最新版本, 按本次审阅依据提交. 示例订单退款增加 `orderRevision`, 保留原支付 `revision`. 更新操作文档后从实际宿主重新生成客户端.
- 路由列表按 `loadPage(params)` 查询完整的 `items` 和 `totalCount`. 使用 `errorPolicy: "none"` 并保留查询异常. 组件弹窗使用 `configureForm`, 模板表单使用 `mutation.openForm`. 角色编辑页按路径 ID 打开, 记录名由详情提供.

- 新建账号时, 身份模块只保存实际提供的联系方式. 短信注册要求手机号, 邮箱可选. 通过用户名创建账号时可以省略两种联系方式. 下游应按可空字段读取邮箱. 存量账号的邮箱保持原值, 清理旧占位地址前需核实该地址的归属.
- 升级身份模块时, 客户端继续提交密码摘要. 创建/注册/重设密码和登录校验统一将摘要转为大写. 如果旧账号曾使用未规范化的摘要入库且无法登录, 需由管理员重设密码. 升级过程保留原有加盐哈希.
- GraphQL 在业务校验失败或抛出 `UserFriendlyException` 时, 通过 `errors[].message` 和 `errors[].extensions.code` 返回原因与错误码. 普通用户访问管理员模拟规则返回 HTTP 403. 版本冲突仍返回 HTTP 409. 若用户名/手机/邮箱重复, 则用户页应标记对应字段并保留其他输入. 若预览或确认转移时组织已被删除/改码/替换, 则系统应返回 409. 当操作人确认刷新后, 转移页应重新读取成员和组织. 重新选择并预览后再确认. 参见[错误原因](docs/并发写入.md#区分写入结果).
- 请求和响应追踪对密码/令牌/验证码等敏感内容脱敏. 当操作需跳过追踪时, 在 query/mutation/subscription 的操作声明上使用 `@noLog`.
- 当字段只在特定操作中包含敏感内容时, 在相应 GraphQL 根字段上[声明日志遮蔽范围](framework_modules/Geex.Extensions.Logging/README.md#按操作遮蔽字段). 追踪和审计共用这份声明.
- 管理端默认 Apollo 链路遇到文件时自动使用 multipart. 迁移上传组件时, 从上传请求完成回调确认结果. 当界面销毁时, 停止回写表单控件.

- 编辑用户/角色/组织/消息时, 用 `HotChocolate.Optional<T?>` 表达可省略的字段. 当调用方省略字段时, 实体保留原值. 可清空的标量接受 `null`, 集合用 `[]` 清空. 非空字段和集合显式传入 `null` 时返回校验错误. GraphQL 将业务校验异常 `ValidationFailed` 映射到 HTTP 400 和 `errors[].extensions.code` 中的 `VALIDATION_ERROR`. `false` 和 `0` 是有效输入. 创建/整项替换和独立指令沿用各自的业务契约.
- 角色和组织的多参数更新分别改为 `IRole.UpdateRole(UpdateRoleRequest request)` 和 `IOrg.UpdateOrg(UpdateOrgRequest request)`. 用户编辑改为 `await user.EditAsync(request)`. 从当前工作单元跟踪查询用户/角色/组织, 将同一条已审阅记录的 `Id` 和 `Revision` 传入请求. 若对象未被跟踪或请求指向其他记录, 则实体应在变更数据前拒绝编辑. 组织名称或类型变化由实体触发提交后的缓存刷新. 迁移项目时检查调用方, 从更新后的宿主 Schema 重新生成操作类型.
- 用户名创建后固定. 编辑用户不再接收 `username`. 创建时填写用户名, 之后只读.
- 租户不提供删除. 停用或重新启用走 `setTenantAvailability`, 提交目标 `isEnabled` 和预览版本.
- 认证刷新改用 `await geex.authentication.init(true)` 或 `await geex.init(true)`. 原 `reload()` / `loadUserData()` 已移除.
- 当管理端提交 Mutation 时, Apollo 默认拒绝带 GraphQL 错误的结果. 将字符串批量调用和 `filterBatchIds` 重写迁移到[类型化批量操作与模块校验](frontend_libs/geex-angular/README.md#batch-operations-in-v11), 并核对[模块注册表和模板名称](frontend_libs/geex-module-schematics/README.md).
- 新增业务模块时, 使用 [`geex generate`](frontend_libs/geex-module-schematics/README.md) 生成创建/编辑/查询和权限契约. 删除/状态变更/批量操作由项目实现. 追加字段沿用同一命令. [采购订单夹具](scripts/testing/fixtures/purchase-order/README.md) 演示在隔离宿主中扩展示例.
- [路由列表](frontend_libs/geex-angular/README.md#routed-lists-and-editors-in-1100)使用 `search()` 提交筛选, 实现 `loadPage(params)` 返回分页数据. 独立编辑页分别声明详情与表单类型. 由 `EditPageLayoutComponent` 接收表单和保存函数, 按 `form.dirty` 保护未保存输入, 用 `form.getChanges()` 生成[编辑差量](frontend_libs/geex-angular/README.md#saving-and-confirming-changes-in-1100). 若无可提交的更改, 则编辑页应提示并留在原页.
- GraphQL 递归检查已传入的子对象和列表元素上的 `[Validate]` 规则. 父字段无需重复标注. 若第二个成员的邮箱不符合规则, 则 `errors[].extensions.fieldPath` 指向 `argument 'input'.members[1].email`. 可选子对象省略时跳过子字段检查.
- 诊断 GEEX003 对依赖实体日期的 `DateTime.AddMonths`/`AddYears` 报警, 包括常量参数. 查询边界应在查询外计算, 逐行运算应先取回日期再按日历计算. `AddDays` 仍可在查询中使用.
- `GEEX008` 按规则工厂签名提示缺参或错型. 迁移时逐一核对 `[Validate]`, 例如 `[Validate(nameof(ValidateRule.LengthMax), [10], "编码过长")]`. 缺参/无效规则在 Schema 装配时报告字段和规则, 取消校验应移除对应声明.
- 泛型校验按输入的实际数值类型或列表元素类型绑定. 省略可选参数时采用规则工厂的默认值. 例如 `[Validate(nameof(ValidateRule.Range), [1, 10])]` 可分别校验整数和小数. `ValidateRule.ChinesePhone()` 与 `ChinesePhoneNumberType` 都要求 11 位 ASCII 数字和有效号段.
- 组合规则使用 `&` 或 `|`, 例如 `ValidateRule.Regex("^[A-Z]{2,8}$") & ValidateRule.LengthMax(6)`. 需要传递字符串时, 使用组合结果的 `RuleKey`. `ValidateRule.FileExtension([".jpg", ".png"])` 的参数按 JSON 数组编码. 保存过旧扩展名规则键的应用应使用原扩展名列表重新生成键.
- `GEEX011` 以 Info 提示直接使用 `Optional<T>.Value` 覆盖属性的写法. CodeFix 加上 `HasValue` 条件, 显式置空的校验仍由业务操作处理.
- MediatX 用法提示 `GEEX001`/`GEEX002` 默认为 Info. 校验规则名为 `GEEX008`, 权限格式/权限声明为 `GEEX009`/`GEEX010`. 对诊断编号有显式配置的项目需同步核对.

### 联系方式和消息投递升级检查

`readMessages` 和 `unreadMessages` 现在分页返回 `ReceivedMessage`. 管理端通过 `geex.messaging.unreadMessages()` 读取快照. 从每条选中项取 `receipt { id generation }` 组成 `receipts`, 用 `markMessagesRead(receipts, userId)` 或 `MarkMessagesReadRequest.Receipts` 提交. `receipt.id` 属于个人投递, 与正文 ID 分开. 多条已读需 MongoDB 事务. 首次投递及存量未写代次的记录返回空串, 无需回填. 同步升级写入端, 避免旧版重发漏记代次. 撤回后重建更换投递 ID, 原记录重发更新代次. 若任一投递不匹配, 则刷新后重新选择. 若 `unreadRefreshFailed()` 为真, 则页面应保留快照并提供 `loadUnreadMessages()` 重试.

在启用 V11 前暂停相关写入. 在每个目标库运行以下只读检查. `TenantCode` 缺失/`null`/空串先按宿主一起查重. 投递按租户/消息 ID/收件人 ID 查重.

```javascript
for (const field of ["PhoneNumber", "Email"]) {
  db.User.aggregate([
    { $match: { [field]: { $gt: "" } } },
    { $group: { _id: { tenant: { $ifNull: ["$TenantCode", ""] }, value: "$" + field },
                ids: { $push: "$_id" }, count: { $sum: 1 } } },
    { $match: { count: { $gt: 1 } } }
  ]).forEach(printjson)
}
db.User.countDocuments({ TenantCode: null })
db.MessageDistribution.countDocuments({ TenantCode: null })
db.MessageDistribution.aggregate([
  { $group: { _id: { tenant: { $ifNull: ["$TenantCode", ""] }, message: "$MessageId", recipient: "$ToUserId" },
              ids: { $push: "$_id" }, count: { $sum: 1 } } },
  { $match: { count: { $gt: 1 } } }
])
```

1. 核对用户的真实租户. 为业务租户用户补齐正确编码, 将确认属于宿主的用户的 `TenantCode` 统一为 `""`. 若仍有缺失或 `null`, 则 Identity 拒绝启动.
2. 按用户 ID 核对重复的手机号/邮箱及找回账号的归属. 更正错误值, 无有效联系方式时保存 `null`. 不同租户可以使用相同联系方式.
3. 对照正文和收件人核实投递归属, 补齐业务租户编码, 将确认属于宿主的投递的 `TenantCode` 统一为 `""`. 若仍有缺失或 `null`, 则 Messaging 拒绝启动. 根据实际发送与阅读记录确认应保留的投递 ID 和已读状态, 处理相关引用后再合并. 升级过程不会自动选择保留哪条记录.
4. 重跑检查, 确认计数为零且聚合无结果. 启动后通过 `db.User.getIndexes()` 核实 `TenantCode_1_PhoneNumber_1` / `TenantCode_1_Email_1` 均为带对应字段 `$gt: ""` 条件的唯一索引. 通过 `db.MessageDistribution.getIndexes()` 核实 `TenantCode_1_MessageId_1_ToUserId_1` 为唯一索引. 若索引创建失败, 则应在恢复写入前排除重号并重新验证.

### 身份与租户升级检查

暂停其他实例写入后, 按实际集合名执行只读核对. 以下两条分别列出同一租户的多个默认角色和身份无法匹配的账号. 宿主的空串/缺失字段/null 作为同一范围.

```javascript
db.Role.aggregate([
  { $match: { IsDefault: true } },
  { $group: { _id: { $ifNull: ["$TenantCode", ""] }, ids: { $push: "$_id" }, count: { $sum: 1 } } },
  { $match: { count: { $gt: 1 } } }
])
db.User.aggregate([
  { $match: { TenantCode: { $exists: true, $nin: ["", null] } } },
  { $lookup: { from: "Tenant", localField: "TenantCode", foreignField: "Code", as: "tenant" } },
  { $match: { "tenant.0": { $exists: false } } },
  { $project: { _id: 1, TenantCode: 1 } }
])
```

1. 若存在多个默认角色, 则[迁移](framework_modules/Geex.Extensions.Identity/src/Core/Migrations/_639335332363579034_default_role_selection.cs)应报告冲突候选并停止. 经业务确认后保留至多一个默认角色再执行迁移. 新增的 `DefaultRoleSelection` 按租户编码唯一, 保存可空角色 ID 和版本. `Role.IsDefault` 保留为同事务更新的列表筛选字段. 通过 `MakeDefault` 或角色命令调整选择. 当删除允许删除的默认角色时, 同一租户可暂时没有默认角色.
2. 对无法匹配租户的账号逐项核实归属及关联数据后再单独迁移. 当用户选择租户时, 管理端应在确认租户存在且启用后保存选择. 清空编码表示显式选择宿主. 若已保存的租户失效, 则注册页应保留原编码供纠正. 若查询失败, 则页面应提供刷新入口. 短信注册及关联注册在创建账号前校验选择, 并在注册事务中检查租户版本.

### 角色编码升级检查

[角色索引](framework_modules/Geex.Extensions.Identity/src/Core/Entities/Role.Convention.cs)覆盖全部角色. 在升级窗口暂停写入, 在各目标数据库执行以下只读检查. 宿主角色的缺失租户字段/`null`/空串属于同一范围.

```javascript
db.Role.aggregate([
  { $group: { _id: { tenant: { $ifNull: ["$TenantCode", ""] }, code: "$Code" },
              ids: { $push: "$_id" }, count: { $sum: 1 } } },
  { $match: { count: { $gt: 1 } } }
])
db.Role.countDocuments({ TenantCode: null })
```

1. 若聚合返回记录, 则维护者应先按角色 ID 核对成员/授权/内置角色及按编码调用的业务, 人工确定保留和改码的对象. 保留角色 ID. 重新执行聚合, 直至无重码.
2. 若计数大于零, 则维护者应核实这些记录的实际归属. 对确认属于业务租户的记录补齐真实租户编码并再次查重. 当剩余记录全部确认属于宿主且没有重码时, 可在该库执行 `db.Role.updateMany({ TenantCode: null }, { $set: { TenantCode: "" } })`. 该条件同时匹配缺失字段. 期望回读计数为零.
3. 启动候选并核对 `db.Role.getIndexes()` 中的 `TenantCode_1_Code_1` 已设置 `unique: true`. 若同租户仍有重码, 则 MongoDB 会拒绝创建唯一索引. 若宿主租户键仍未规范化, 则 Identity 会拒绝启动. 以上检查在自动业务迁移之前生效.

## 仓库文档

- [项目决策记录](docs/项目决策记录.md) 按主题说明技术选择/理由和适用版本.
- [并发写入默认方案](docs/并发写入.md) 统一编辑/预览/批量操作和后台任务的版本校验/冲突恢复/幂等重试及验收用例.
- 开发指南: [项目结构与实体 partial 约定](https://docs.geexcode.com/docs/main/getting-started/project-structure).
- 公共能力: [Enumeration API](docs/enumeration.md) / [MongoDB 查询](framework_modules/Geex.MongoDB.Entities/README.md).
- 模块与前端: [Settings](framework_modules/Geex.Extensions.Settings/README.md) / [Captcha](framework_modules/Geex.Extensions.Captcha/README.md) / [ApprovalFlows](framework_modules/Geex.Extensions.ApprovalFlows/README.md) / [Favorites](framework_modules/Geex.Extensions.Favorites/README.md) / [BlobStorage](framework_modules/Geex.Extensions.BlobStorage/README.md) / [Backups](framework_modules/Geex.Extensions.Backups/README.md) / [BackgroundJob](framework_modules/Geex.Extensions.BackgroundJob/README.md) / [Geex Angular](frontend_libs/geex-angular/README.md).
- 开发验证: [测试规范](docs/Geex项目AI测试硬性规范.md) / [测试编写指南](scripts/testing/README.md).

文档按公共能力和模块维护当前 API/配置/使用约束. 普通修复按影响维护测试代码, 文档仅在所属契约/使用说明或通用编写方法变化时更新, 不按单次任务新增改动说明或测试专项文档. 本次验证范围/结果/缺陷保存在运行证据包中, 变更经过由提交记录或 PR 说明承载.

## 贡献指南

欢迎对Geex框架做出贡献！请遵循以下步骤：

1. Fork本仓库
2. 创建特性分支 (`git checkout -b feature/amazing-feature`)
3. 提交更改 (`git commit -m 'Add some amazing feature'`)
4. 推送到分支 (`git push origin feature/amazing-feature`)
5. 开启Pull Request

## 许可证

本项目采用MIT许可证 - 详情请参阅LICENSE文件
