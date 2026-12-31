# .NET 框架与扩展

## 后端业务设计

1. 当业务操作可由实体直接发起时, 开发者应优先在 ActiveEntity 中实现该行为.
2. 当操作无法自然归属于单个实体时, 开发者应使用 Request + Handler 组织业务逻辑.
3. 当多个场景复用查询逻辑时, 开发者应优先提取 `IQueryable<T>` 扩展方法.
4. 实体主文件应集中定义数据/行为/业务校验.
5. `<Entity>.Convention.cs` 应集中定义存储映射/GraphQL 类型映射及索引配置.
6. 每项操作的输入契约应明确各字段的必填性/可修改性/默认值.
7. 输入契约应区分字段省略与显式传入空值的含义.
8. 设计公共能力时, 开发者应优先复用 Geex 的模块/接口约定/依赖注入/工作单元及类型发现机制.

## Analyzer 设计

1. 当新增独立诊断规则时, 开发者应为其分配唯一且稳定的诊断编号.
2. 当诊断仅涉及推荐写法或开发规范时, 开发者应选择不阻断编译的诊断级别.
3. 当分析器能从现有代码推导出等价的推荐写法时, 开发者应优先提供 CodeFix.
4. 当规则识别框架类型和方法时, 分析器应优先使用 Roslyn 语义模型解析实际符号.
5. 当验证诊断规则时, 开发者应同时覆盖应触发诊断的写法和应免于诊断的合法场景.

## 确定构建范围

- 修改模块装配时, 开发者应从宿主入口跟踪 `DependsOn`/模块选项及 [GeexModule](Geex.Abstractions/src/GeexModule.cs) 的程序集注册.
- 使用 [Geex.Tests 宿主](Geex.Tests/TestModule.cs) 时, 开发者应核对实际启用的模块与被替换的服务.
- 修改公共接口或持久化行为时, 开发者应按[框架维护技能](../skills/geex-framework-maintenance/SKILL.md)核对实现/扩展/真实调用方.
- 涉及诊断或生成方法时, 开发者应按 [Analyzer 技能](../skills/geex-analyzer/SKILL.md)核对编译输入.
- 构建前, 开发者应按 [SDK 配置](../global.json) 核对实际 SDK.
- 选择构建目标时, 开发者应从[主解决方案](framework_modules.sln)和工程引用确认本次构建是否包含目标测试.
- 若本轮构建未包含目标工程且测试入口也不构建该工程, 则开发者应在测试前单独构建该工程.
- 复核发布构建时, 开发者应按[工作流](../.github/workflows/publish.yml)以 Release 先构建 `Geex.Analyzer`, 再构建主解决方案.
- 调用带 `--no-build` 的 [NuGet 打包脚本](../scripts/pack-nuget.ps1)前, 开发者须核对打包清单与本次 Release 产物.

## 运行有状态测试前

- 使用 [TestApplicationFactory](Geex.Tests/TestApplicationFactory.cs) 时, 执行者应先读 [IntegrationTestDataCleaner](Geex.Tests/IntegrationTestDataCleaner.cs), 按输出目录的 `appsettings.json`/`appsettings.Test.json`/环境变量的顺序核对生效配置.
- 当 `PIMS_TEST_DATABASE` 为 `pims-flow-api` 时, 清理器跳过下表操作, 执行者应确认资源由 PIMS 固定执行器准备和回收.
- 对启用该清理器的其他配置, 启动宿主前, 执行者须确认下表中适用的目标和清理权限.

| 清理器的操作 | 执行者须确认的范围 |
| --- | --- |
| 删除 MongoDB 库 | 实际实例/库名和删库权限 |
| 清空 Redis 逻辑库 | 实际实例/库号和清空权限 |
| 递归删除 Blob 目录 | 目录绝对路径和递归删除权限 |

- 使用独立工厂或直接创建客户端时, 执行者应另查连接和清理路径.
- 使用[扩展宿主](Geex.Tests/ExtensionTestApplicationFactory.cs)时, 执行者应核对其独立的 MongoDB 和 Redis 配置. 连接变量沿用[审批测试配置](Geex.Extensions.ApprovalFlows/README.md), Redis 库号由 `GEEX_APPROVAL_TEST_REDIS_DATABASE` 指定, 默认 0.
- 运行[事务用例](Geex.Tests/FeatureTests/UnitOfWork.Tests.cs)前, 执行者须核对测试宿主数据库内 `SessionTest` 和 `TestEntity` 集合的清理权限.
- 若无法确认隔离或共享资源的使用及清理授权, 则执行者应暂停相关用例并记录阻塞.
- 在阻塞期间, 执行者应在已授权范围内继续不依赖该资源的验证.

## 按行为选择回归

| 受影响行为 | 执行者应核对的入口与覆盖范围 |
| --- | --- |
| 关联导航/批量加载 | 按 [MongoDB 查询说明](Geex.MongoDB.Entities/README.md) 用[隔离执行器](../scripts/testing/test-batchload.ps1)从源码快照在隔离容器内构建 ORM 和宿主测试, 核对发现与执行的用例. |
| 动态枚举 | 按 [Enumeration 契约](../docs/enumeration.md) 运行[动态枚举脚本](../scripts/testing/test-enumeration-dynamic.ps1), 用 `-Executor` 指明实际执行者. |
| Blob 存储/共享文件 | [Blob 验证脚本](../scripts/testing/test-patch-extraction.ps1) 单独构建 [BlobStorage 测试工程](Geex.Extensions.BlobStorage/tests/Geex.Extensions.BlobStorage.Tests.csproj), 并筛选 Backups 的部分存储回归. |
| 下载认证/响应 | 在 [Backups 测试工程](Geex.Extensions.Backups/tests/Geex.Extensions.Backups.Tests.csproj) 用 `FullyQualifiedName~DownloadResponseTests` 单独选择[下载回归](Geex.Extensions.Backups/tests/DownloadResponseTests.cs), 以回环 HTTP/测试会话/替身查询验证响应. |
| 备份生命周期 | 按 [Backups 测试说明](Geex.Extensions.Backups/TESTING.md) 和[执行脚本](../scripts/testing/test-backups.ps1)选择后端/前端或两端. 发布工作流仅覆盖部分后端用例. |
| 收藏接口/前端操作 | 按 [Favorites 验证说明](Geex.Extensions.Favorites/README.md) 从本次宿主导出 Schema, 交给[前端契约测试](../frontend_libs/AGENTS.md)使用. |
| 分布式事件投递/回退队列 | 按 [RabbitMQ 验证说明](Geex.MediatX/TESTING.md)单独运行集成工程, 使用独立代理和 MongoDB 副本集. |
| 存量数据归属/支付核账升级 | 执行者应按[公共仓库 PR](../scripts/testing/practices.md#公共仓库-pr)运行 `-Suite Upgrade`, 核对[启动拒绝和修复后的业务回读](Geex.Upgrade.Tests/UpgradeTests.cs). |

- 验证动态枚举生成常量的编译行为时, 执行者应另查生成器.
- 验证应用登录及图片预览时, 执行者应从实际宿主操作.

## 两个测试宿主的执行顺序

当运行 Geex.Tests 的默认宿主和扩展宿主时, 执行者应为每个宿主启动独立的测试进程. 两个宿主使用独立的模块注册和数据库, 同一进程中的 MongoDB 类型映射会相互影响. 默认宿主保留后台任务调度, 其中支付超时扫描由测试显式触发, 避免定时执行与手动执行争用同一批支付单. 扩展宿主服务于审批生命周期/收藏/备份/模拟渠道测试, 暂停 Cron 调度和自动备份. 使用扩展宿主的测试类应继承 `ExtensionTestsBase`, 以便按 `Host` 分组. 在已构建 Release 且已确认两套隔离数据源后, 从仓库根分开运行以下命令.

```powershell
dotnet test framework_modules/Geex.Tests/Geex.Tests.csproj -c Release --no-build --no-restore --filter 'Host!=Extensions'
dotnet test framework_modules/Geex.Tests/Geex.Tests.csproj -c Release --no-build --no-restore --filter 'Host=Extensions'
```

当测试范围排除性能时, 执行者应在第一条命令的筛选表达式中追加 `&Category!=Performance`. 大文件上传的内容回读保留在常规验证中.

## 汇总框架覆盖率

- 采集覆盖率时, 执行者应在各工程的测试命令中加入 `--settings scripts/testing/framework.runsettings --collect "XPlat Code Coverage"`, 按工程和宿主单独保存结果. 若工程未引用 Coverlet, 则执行者应通过 `--test-adapter-path` 指定已还原的采集器目录.
- 汇总前, 执行者应核对源码/构建输入和各工程的实际执行结果. 在仓库根运行 `node scripts/testing/merge-framework-coverage.mjs`, 将同一轮选定的各份 `coverage.json` 路径逐一作为参数传入. [汇总器](../scripts/testing/merge-framework-coverage.mjs)合并同一位置在不同宿主的命中, 重复程序集的可测位置不一致时停止.
- 报告发布包的整体覆盖率时, 执行者应对照[打包清单](../scripts/pack-nuget.ps1)核对汇总中的程序集和缺失项. 结果只统计采集器实际记录的源码行和分支.
