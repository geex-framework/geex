---
name: geex-graphql
description: 实现或排查 Geex Hot Chocolate Query/Mutation/Subscription 及客户端契约. 用于 Schema 字段缺失/分页筛选/操作文档与片段/GraphQL Code Generator 或 gqlgen/生成类型与实际响应不一致.
---

# Geex GraphQL 契约

从目标操作和实际调用它的宿主开始. 查服务端 Geex/Hot Chocolate 引用, 以及客户端锁定的 GraphQL 工具链. 找到一对当前可工作的字段与操作. 多个宿主暴露同名操作时, 分别核对 Schema 和运行时 API, 记录每一份输入的来源.

## 服务端变更

1. 从实际启动模块追到声明字段的程序集, 找 `QueryExtension<T>`/`MutationExtension<T>`/`SubscriptionExtension<T>` 或项目已使用的等价配置. 对照根类型名/字段名/参数/授权/返回类型. 字段不能被发现时先查启用模块和扩展注册. 需要写字段或核对订阅时读[根扩展与操作示例](references/operations.md).
2. 查询沿用业务数据范围. 若由中间件完成分页/过滤/排序, 在交给中间件前保留可翻译的查询. 变更沿用已有命令和保存边界. 验证提交后重查, 对失败也要检查响应中的 `errors` 和持久化状态.
3. 按目标项目约定构建, 从受影响的宿主取得本次 Schema. 对比字段/输入必填性与默认值/枚举/接口实现/自定义标量. 若只有离线 SDL, 标明它对应的宿主与版本.

在 v11 中, 对使用 `Optional<T?>` 的编辑请求分开验证省略/清空/显式赋值. 对照错误响应中的 `extensions.code` 和 `fieldPath` 定位嵌套成员. 分别检查 HTTP 400 的输入校验失败和 HTTP 409 的版本冲突.

## 客户端变更

- 当宿主采用 Geex CLI 时, 从 `client/admin/ClientApp` 执行 `pnpm exec geex check`. 更新操作源文档后使用 `pnpm exec geex check --write` 生成客户端, 再运行只读检查. 若使用离线 Schema, 则各次命令都应传入同一份 `--schema <文件路径>`.
- 若升级检查报告 `migration.obsolete`, 则先核对报告路径/导入方和当前模块 API. Blob 删除使用 `ids`, `checkTenant` 从 `TenantCheckResult` 选取 `code/name/isEnabled`. 手动迁移定制内容和引用. 只有在获准清理并确认没有其他调用方后才执行 `pnpm exec geex check --write --remove-obsolete`, 随后用同一 Schema 复检并编译调用方.
- 若报告指向已定制的旧页面, 则按路径复查路由和引用. 旧项目还需核对 `src/app/features/auth/pages` 下的 `lock.page.ts` 和 `register-result.page.ts`. 保留的定制功能迁到项目自有路径后重新检查.
- 从调用处的导入追到操作和片段. 同一业务的列表/导出/详情可能各自内联选集, 逐一确认哪些消费方共享片段. 在 monorepo 先核实生效的工作区锁文件与安装版本, 再查目标包的 `package.json` 脚本及其实际选择的 `.graphqlrc.*`/`codegen.*` 等配置, 核对工作目录/`schema`/`documents` 正反匹配/`generates` 和 preset. 服务地址/环境变量/本地 SDL/客户端扩展按目标项目解析. 运行时 Apollo 的地址及订阅通道也要对应目标宿主.
- `near-operation-file` 可在源文件旁生成 `*.gql.ts`. 如果有纳入输入的 `.gql` 或内嵌文档, 修改源文档并运行所属包的生成命令. 如果是排除在生成输入外的手写操作, 确认它不属于任何生成输出, 再维护其 `graphql-tag` 文档和类型. 单凭后缀或 `gql` 导入无法判定归属.
- 生成后检查变更范围/共享类型/操作变量与返回值, 接口或联合类型变化时还要查 `possibleTypes` 等缓存映射. 出现大量无关差异时先核对 Schema 来源与工具版本. 若目标服务不可用, 可使用该项目支持且版本可追溯的导出文件, 说明覆盖范围.
- 需要在生成前离线核对纯 SDL 和操作文件时, 可用[本地操作校验脚本](scripts/check-operations.cjs). 从能解析 `graphql` 包的目标客户端目录运行. 参数和限制见[离线检查](references/operations.md#offline).

按宿主说明构建并运行对应测试. 对变更的操作检查真实身份下的变量/返回字段/错误和调用页面, 包括空结果与一次翻页或失败重试. 只执行了文本校验或生成时如实标明.
