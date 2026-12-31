# R8 已删除组织的 HTTP 回执

[任务状态](任务状态.md)记录的跨页签场景在订阅延迟时收到 HTTP 500 和业务码 `NotFound`. 根据[错误契约 D07](../../项目决策记录.md)和[客户端错误分类](../../../frontend_libs/geex-angular/src/mutation.ts), 本轮从 GraphQL 的真实更新入口核对响应. 仅调整全部错误均为业务 `NotFound` 的 HTTP 状态. 混合错误及其他异常沿用原有分类.

Geex `d8c01fe3` 的 `codex/geex-v11-final` 分支已有本轮审批代码和测试变更. 按[框架验证入口](../../../framework_modules/AGENTS.md)为本轮新建独立 MongoDB 副本集与 Redis. 证据保留在 `.test-evidence/v11-scene-1229-notfound/`. 页面联测及对外说明由主会话统筹.

## 复现和修改

[组织编辑](../../../framework_modules/Geex.Extensions.Identity/src/Core/IdentityEdits.cs)在记录缺失时抛出业务异常. [错误过滤器](../../../framework_modules/Geex.Abstractions/src/LoggingErrorFilter.cs)保留异常并设置业务码. [响应格式化器](../../../framework_modules/Geex.Abstractions/src/Gql/GeexHttpResponseFormatter.cs)原先将该异常映射为 HTTP 500. 在现有冲突分类后增加全部错误均为 `NotFound` 的判断, 返回 HTTP 404. 保留原有权限/校验/冲突分支及未知错误处理.

在 [IdentityTenantRelationsTests](../../../framework_modules/Geex.Tests/FeatureTests/Identity.TenantRelations.Tests.cs) 新增 `RenamingAnOrganizationDeletedSinceReviewReturnsNotFound`. 通过真实测试宿主建立组织, 管理员经 GraphQL 读取版本后确认删除, 再携带旧版本请求改名. 核对唯一错误的路径为 `updateOrg`, 业务码为 `NotFound`, 然后通过新作用域回读确认组织未恢复.

- `red/run.trx` 命中 1 项, 只在最后的 HTTP 状态断言失败, 预期 404, 实际 500.
- `green/run.trx` 同一用例 1/1 通过. `build-red` 和 `build-final` 各自先构建 Analyzer 再构建 Release 解决方案, 两次均为 .NET SDK 10.0.401. `after.sha256` 之间只有响应格式化器一项变化.
- 直接加载最终 Release 程序集, 用受控异常经过实际过滤器和格式化器. `matrix.json` 中 `application/json` 与 `application/graphql-response+json` 各 8 组, 合计 16/16 符合预期. 单个或多个纯 `NotFound` 为 404. 与未知异常混合的两种顺序及与冲突混合时均为 500, 与校验错误混合时为 400. 纯冲突为 409, 未分类异常为 500. 该项只验证组件组合.

## 宿主回归

Core 和 Extensions 使用独立的 `dotnet test` 进程/分库和独立文件目录. 在测试前逐文件复核输入与 Release 测试产物, 运行时用 `--no-build --no-restore`. MongoDB 6.0.25 副本集和 Redis 7.2.4 仅绑定回环端口 27968 和 16968, 数据目录使用 tmpfs.

- `Host=Extensions` 在 `extensions/run.trx` 中 197/197 通过, 按发现清单逐项核对名称. `extensions/schema.graphql` 与本轮审批回归的 `v11-scene-1229-approval/extensions-final/schema.graphql` 摘要相同, SHA256 为 `7F645641878340BCE9ED438FD9C34A78F2900C56313CE3A7700A983E095E2557`.
- `Host!=Extensions&Category!=Performance` 在 `core/run.trx` 中 1476/1476 通过. 对照 `gx11-1229/core-1` 只增加上述回归, 其中已包含 `green` 的用例. 真实异常的审计回归仍收到 500.

`verified.json` 记录两组和定向复测的时间/测试数/TRX 摘要. 所有执行 ID 在各自报告中唯一, 实际名称与发现清单一致, 无失败或跳过. 两次构建均有警告, 无错误. 结束后逐项复核最终版 1698 个构建输入和 733 个测试宿主输出, 摘要未变. 2026-12-29 14:46 UTC+8 完成本轮专用实例的回收, `cleanup.txt` 确认容器/网络/卷/监听无残留.

本记录仅覆盖服务端框架组和格式化器. 性能组未纳入本次范围. 浏览器跨页签复验和应用接入结果见[任务状态](任务状态.md).
