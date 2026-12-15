# .NET 框架与扩展

## 后端业务设计

1. 当业务操作可由实体直接发起时, 开发者应优先在 ActiveEntity 中实现该行为.
2. 当操作无法自然归属于单个实体时, 开发者应使用 Request + Handler 组织业务逻辑.
3. 当多个场景复用查询逻辑时, 开发者应优先提取 `IQueryable<T>` 扩展方法.
4. 当组织实体代码时, 开发者应将数据/行为/业务校验集中在实体主文件, 将存储映射/GraphQL 类型映射及索引配置放在 `<Entity>.Convention.cs`.
5. 当设计输入参数时, 开发者应按操作明确各字段的必填性/可修改性/默认值, 区分省略字段和显式传入空值的含义.
6. 当设计公共能力时, 开发者应优先复用 Geex 的模块/接口约定/依赖注入/工作单元及类型发现机制.

## Analyzer 设计

1. 当新增独立诊断规则时, 开发者应为其分配唯一且稳定的诊断编号.
2. 当诊断仅涉及推荐写法或开发规范时, 开发者应选择不阻断编译的诊断级别.
3. 当分析器能从现有代码推导出等价的推荐写法时, 开发者应优先提供 CodeFix.
4. 当规则识别框架类型和方法时, 分析器应优先使用 Roslyn 语义模型解析实际符号.
5. 当验证诊断规则时, 开发者应同时覆盖应触发诊断的写法和应免于诊断的合法场景.

## 确定构建范围

- 当修改模块装配时, 开发者应从宿主入口跟踪 `DependsOn`/模块选项及 [GeexModule](Geex.Abstractions/src/GeexModule.cs) 的程序集注册. 使用 [Geex.Tests 宿主](Geex.Tests/TestModule.cs) 时核对实际启用的模块与被替换的服务.
- 当修改公共接口或持久化行为时, 开发者应按 [框架维护技能](../skills/geex-framework-maintenance/SKILL.md) 核对实现/扩展/真实调用方. 涉及诊断或生成方法时, 另按 [Analyzer 技能](../skills/geex-analyzer/SKILL.md) 核对编译输入.
- 当选择构建目标时, 开发者应按 [SDK 配置](../global.json) 核对实际 SDK, 从 [主解决方案](framework_modules.sln) 和工程引用确认目标测试是否包含在本次构建中. 未覆盖的工程单独构建.
- 当复核发布构建时, 开发者应按 [工作流](../.github/workflows/publish.yml) 先构建 `Geex.Analyzer`, 再以 Release 构建主解决方案. [NuGet 打包脚本](../scripts/pack-nuget.ps1) 使用 `--no-build`, 调用前须核对打包清单与本次 Release 产物.

## 运行有状态测试前

- 当用例使用 [TestApplicationFactory](Geex.Tests/TestApplicationFactory.cs) 时, 执行者应先读 [IntegrationTestDataCleaner](Geex.Tests/IntegrationTestDataCleaner.cs). 初始化时清理器从输出目录的 `appsettings.json`/`appsettings.Test.json` 和环境变量依次取值, 可删除配置的 MongoDB 库/清空 Redis 逻辑库/递归删除 Blob 目录. 启动前逐项确认实际实例/库名或库号/目录绝对路径和清理权限.
- 当 `PIMS_TEST_DATABASE` 为 `pims-flow-api` 时, 清理器跳过上述操作. 执行者应核实资源确由 PIMS 固定执行器准备和回收.
- 当用例使用独立工厂或直接创建客户端时, 执行者应另查其连接与清理路径. [审批工厂](Geex.Tests/FeatureTests/ApprovalFlowLifecycle.Tests.cs) 使用独立的 MongoDB 和 Redis 配置, [事务用例](Geex.Tests/FeatureTests/UnitOfWork.Tests.cs) 会在测试宿主数据库内清理 `SessionTest` 和 `TestEntity` 集合.
- 如果无法确认隔离或共享资源的使用及清理授权, 执行者应暂停依赖该资源的用例, 记录阻塞, 继续不依赖该资源的验证.

## 按行为选择回归

| 受影响行为 | 执行者应核对的入口与覆盖范围 |
| --- | --- |
| 关联导航/批量加载 | [MongoDB 查询说明](Geex.MongoDB.Entities/README.md) 和 [隔离执行器](../scripts/testing/test-batchload.ps1). 脚本在隔离容器内从源码快照构建 ORM 与宿主测试, 核对发现与执行的用例. |
| 动态枚举 | 按 [Enumeration 契约](../docs/enumeration.md) 运行 [动态枚举脚本](../scripts/testing/test-enumeration-dynamic.ps1), 用 `-Executor` 指明实际执行者. 生成常量的编译行为另查生成器. |
| Blob 存储/共享文件 | [Blob 验证脚本](../scripts/testing/test-patch-extraction.ps1) 单独构建 [BlobStorage 测试工程](Geex.Extensions.BlobStorage/tests/Geex.Extensions.BlobStorage.Tests.csproj), 并筛选 Backups 的部分存储回归. |
| 下载认证/响应 | 在 [Backups 测试工程](Geex.Extensions.Backups/tests/Geex.Extensions.Backups.Tests.csproj) 用 `FullyQualifiedName~DownloadResponseTests` 单独选择[下载回归](Geex.Extensions.Backups/tests/DownloadResponseTests.cs). 该组以回环 HTTP/测试会话/替身查询验证响应, 应用登录及图片预览另从宿主验证. |
| 备份生命周期 | 按 [Backups 测试说明](Geex.Extensions.Backups/TESTING.md) 和 [执行脚本](../scripts/testing/test-backups.ps1) 选择后端/前端或两端. 发布工作流只运行其中一部分后端用例. |
| 收藏接口/前端操作 | 按 [Favorites 验证说明](Geex.Extensions.Favorites/README.md) 从本次宿主导出 Schema, 交给 [前端契约测试](../frontend_libs/AGENTS.md) 使用. |

## 两个测试宿主的执行顺序

当运行 Geex.Tests 的默认工厂和审批工厂时, 执行者应为每个工厂启动独立的测试进程. 两个宿主使用独立的模块注册和数据库, 同一进程中的 MongoDB 类型映射会相互影响. 在已构建 Release 且已确认两套隔离数据源后, 从仓库根分开运行以下命令.

```powershell
dotnet test framework_modules/Geex.Tests/Geex.Tests.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName!~ApprovalFlowLifecycleTests&FullyQualifiedName!~FavoritesTests'
dotnet test framework_modules/Geex.Tests/Geex.Tests.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~ApprovalFlowLifecycleTests|FullyQualifiedName~FavoritesTests'
```

当测试范围排除性能时, 执行者应在第一条命令的筛选表达式中追加 `&Category!=Performance`. 大文件上传的内容回读保留在常规验证中.
