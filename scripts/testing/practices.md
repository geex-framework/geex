# 最佳实践验证

在仓库根目录用 PowerShell 7.3 或更新版本执行. 使用 Node.js 24 及 pnpm 10.14, 从前端锁文件安装依赖. [前端构建](../../frontend_libs/AGENTS.md#定位源文件)会写入各包的 `dist`, 先核对当前工作区占用.

~~~powershell
pnpm --dir frontend_libs install --frozen-lockfile
./scripts/testing/test-practices.ps1
~~~

未指定 Schema 时, 该命令构建 geex-angular 并执行该库/CLI 和证据检查的回归用例. 公共仓库的完整 PR 检查还包含其他前端包/独立工程/浏览器和本地安装验证.

## 公共仓库 PR

当库构建完成时, [Angular 产物检查](check-angular-dist.test.mjs)应核对 `frontend_libs/geex-angular/dist` 的文件集合和 Git 内容摘要. 在待提交产物由源码重建并随源码提交后, 可从仓库根执行 `node --test scripts/testing/check-angular-dist.test.mjs` 复验. 比较基准为检出提交, 在发布流程改写版本前执行.

[工作流](../../.github/workflows/practices.yml)在后端/前端/测试脚本/打包脚本/SDK 或该检查自身变化时触发. [组合动作](../../.github/actions/test-server/action.yml)为各个后端工程准备依赖. 数据库/缓存/消息代理由[临时服务脚本](with-test-services.ps1)按套件独立创建和回收. 先确认本机 Docker 上下文/镜像/端口和挂载, 不传业务连接配置. 本地默认使用 [MongoDB 6.0.25 和 Redis 7.2.4](services.compose.yaml) 以及 [RabbitMQ 4](../../framework_modules/Geex.MediatX/tests/MediatX.RabbitMQ.Tests/compose.yaml). 可通过 `GEEX_TEST_MONGO_IMAGE` 和 `GEEX_TEST_REDIS_IMAGE` 指向同版本的本地镜像. 运行脚本不拉取镜像.

| `-Suite` | 执行范围 | 额外依赖 |
| --- | --- | --- |
| Core | 默认宿主, 排除扩展宿主和 Performance | MongoDB 副本集/Redis |
| Extensions | 扩展宿主, 导出当前 GraphQL Schema | MongoDB 副本集/Redis |
| Upgrade | [存量库升级](../../framework_modules/Geex.Upgrade.Tests/UpgradeTests.cs), 分进程检查归属/支付核账/修复后重启 | MongoDB 副本集/Redis |
| Orm | 数据访问, 排除脚本中列明的三组性能测试 | 启用测试命令的独立副本集, 通过进程 ID 限制故障注入 |
| Analyzer / Casbin | 编译器使用场景和授权引擎 | .NET SDK |
| Blob | 文件存储 | PATH 中的 `mongod` |
| Backups | [备份与恢复](../../framework_modules/Geex.Extensions.Backups/TESTING.md) | Redis 容器以及 PATH 中的 `redis-server`/`mongod`/`mongodump`/`mongorestore` |
| RabbitMQ | [工作单元发布/多订阅入账与通知/收货进程恢复](../../framework_modules/Geex.MediatX/TESTING.md) | RabbitMQ + MongoDB 副本集 |

从仓库根使用 PowerShell 7.3 或更新版本和 [SDK](../../global.json). 每次运行使用新进程和新目录. 将 `Extensions` 换成表中任一套件即可单独执行该套件. 框架全包和本地安装测试使用同版本的扩展宿主结果.

~~~powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$id = [guid]::NewGuid().ToString('N')
$server = ".test-evidence/server-$id"
pwsh -NoProfile -File scripts/testing/test-server.ps1 -Suite Extensions -RunId "server-$id"
$schema = "$server/schema.graphql"
pwsh -NoProfile -File scripts/testing/test-practices.ps1 -FrameworkSchema $schema -RunId "packages-$id"
pwsh -NoProfile -File scripts/testing/test-npm-consumer.ps1 -FrameworkSchema $schema -ResultsDirectory ".test-evidence/npm-$id"
pwsh -NoProfile -File scripts/testing/test-npm-consumer.ps1 -Upgrade -FrameworkSchema $schema -ResultsDirectory ".test-evidence/npm-upgrade-$id"
pwsh -NoProfile -File scripts/testing/test-nuget-consumer.ps1 -ServerResults $server -ResultsDirectory ".test-evidence/nuget-$id"
pwsh -NoProfile -File scripts/testing/test-generated-module.ps1 -NpmResults ".test-evidence/npm-$id" -NuGetResults ".test-evidence/nuget-$id" -ResultsDirectory ".test-evidence/dispatch-$id"
pwsh -NoProfile -File scripts/testing/test-generated-module.ps1 -WithPayments -NpmResults ".test-evidence/npm-upgrade-$id" -NuGetResults ".test-evidence/nuget-$id" -ResultsDirectory ".test-evidence/dispatch-upgrade-$id"
~~~

- [服务端](test-server.ps1)使用 Release 独立构建, 将筛选后的发现清单保存到 `plan.json`. [结果核对](check-server-results.ps1)比对执行退出码/`run.trx`/逐项结果并写入 `summary.json`. 同名显示项按出现次数核对. 延迟展开的一组 MemberData 在执行时可对应多条数据. 零发现/漏跑/意外结果/跳过/失败均会阻止通过.
- 提供 `-FrameworkSchema` 时, 入口按工作区依赖顺序构建库和备份页, [逐包执行](test-packages.ps1)注册脚本, 再检查证据工具. [TAP 核对](check-node-results.ps1)要求有效汇总/非零用例/全数通过. `summary.json` 记录 Schema 摘要和每包通过数. 执行[浏览器回归](browser/README.md)时复用本轮已构建的库, 另行构建测试宿主和页面.
- [npm 消费](test-npm-consumer.ps1)安装本地 Angular/Mocking/CLI 归档. 新装时选择模块别名和目录. 使用 `-Upgrade` 时先由 npm 发行版 10.1.1 安装 Mocking 并定制译文, 再切换至本地打包件, 通过同步补齐 GraphQL 操作. 两种路径都在定制查询后再次同步, 核对查询和译文, 冻结锁文件离线重装, 生成并检查客户端. 最后使用包内插件构建[查询入口](fixtures/shipping/operation-client.ts), 在导出的 Schema 上用受控微信数据执行查询并核对其与定制菜单的一致性.
- [NuGet 消费](test-nuget-consumer.ps1)先用发行版 10.1.1 生成默认自提和指定快递的订单. 从同轮 Extensions 构建结果按[发布清单](../pack-nuget.ps1)打本地测试包. [配送程序](fixtures/shipping/Shipping.cs)还原后核对 Geex 和 MediatX 包摘要及实际编译器输入, 同时验证新订单和旧版保存的订单.
- [生成运单](test-generated-module.ps1)在上述 npm 样例的 `shop` 下写入业务模块, 每次复跑使用新的 npm 结果目录. 新装商店核对短信可用且没有支付渠道, 从 10.1.1 升级的商店通过 `-WithPayments` 装配支付模块. 两者分别从[实际宿主](fixtures/generated/Program.cs)读取渠道和 Schema, 用安装的 CLI 生成模块并创建运单. 追加装卸口后重启, 用同一单号核对旧数据/版本冲突/装卸清单和自定义取件标签. 在 `summary.json` 查看回读, 在 `*-packages.json` 核对[还原的本地包和分析器](check-consumer-build.ps1).
- 安装验证需要从公共源或本机缓存取得发行依赖. 候选包使用本轮产物, npm 保留源码清单的版本号, NuGet 使用本轮唯一的预发布版本. 检查范围为指定应用片段. 正式应用升级/站点构建和数据迁移另验. 这些入口不发布包.

[升级宿主](../../framework_modules/Geex.Upgrade.Tests/UpgradeHost.cs)为每个场景分配独立库, 在同一场景内保留数据并重启进程. `upgrade/` 下的回执包含启动拒绝的原因或启动后的读数. 修复归属后按原账号核对角色和未读消息. 支付核账后核对已退/在途/可退金额及请求号的使用范围. 这些用例会主动写入异常数据, 由 `test-server.ps1` 在本轮临时服务中运行.

PR 保留发现计划/执行摘要/命令回执/服务端逐例结果和浏览器 JUnit 及诊断. 在服务端 `results.jsonl` 中, `planIndex` 从 0 开始对应 `plan.json` 的 `tests` 数组. 同名项分别占用各自的位置, 延迟展开的数据行共享方法位置. 计划外结果的索引为 `null`, 核对会失败. 按 `summary.json` 的 `trxSha256` 和逐行的 `executionId` 可在本地 `run.trx` 找到参数/原始输出和异常详情. 逐例结果证明执行情况, 业务判据还要核对测试代码和实际回读.

在本地可从各轮结果目录查看完整日志和浏览器操作记录. 宿主用例保存的业务观察值位于 `api/cases/`, 会话回读单独写入 `session-cache-observation.json`. 下面的真实宿主和独立验收有额外前提.

Core/Extensions 通过 `PostGqlRequest` 收到的响应按单次测试分别写入 `api/graphql/*.jsonl`. 按方法名/时间和步骤号查找身份类别/测试用户 ID/脱敏请求/HTTP 状态和响应. 查询无法解析或包含多个操作时隐藏请求和响应正文. 这些本地文件可辅助核对业务 ID 与回读结果, 直接调用服务或使用其他 HTTP 客户端的用例仍需核对各自的记录. 对外分享前按[证据规范](../../docs/Geex项目AI测试硬性规范.md)复核内容.

## 真实宿主

使用两个已安装依赖的官方宿主和从模板生成的采购订单项目. 为每个项目分别提供根目录及该版本服务端导出的 GraphQL Schema.

~~~powershell
./scripts/testing/test-practices.ps1 -TemplateRoot $template -TemplateSchema $templateSchema -PlatformRoot $platform -PlatformSchema $platformSchema -PurchaseOrderRoot $purchaseOrder -PurchaseOrderSchema $purchaseOrderSchema
~~~

当提供 `-TemplateRoot` 时, CLI 测试还会只读核对完整项目模板中的 Geex 技能/版本清单和 `AGENTS.md` 技能段落. 无需启动宿主时, 将 `GEEX_TEMPLATE_ROOT` 设为模板根目录的绝对路径, 单独执行 `node --test frontend_libs/geex-module-schematics/test/skills.node-test.mjs`.

查看输出目录内的 hosts.json 和各步骤回执. geex check 对照已安装模板/清单/后端注册/前端路由/权限/操作来源和生成结果. 修复未归属的文档和生成文件后, 在宿主根目录执行 `pnpm --dir client/admin/ClientApp exec geex check --schema $schema --write`, 再运行只读检查及宿主的生产构建和业务测试. 选择有权和无权的角色验证操作结果.

每一步的 `<步骤名>.json` 可原样用作 [清单中的命令](schemas/practices-evidence.schema.json#/$defs/command) 和 `fromReceipts` 的输入. `workingDirectory` 是启动命令时的工作目录. `outputDirectory`/`commandRef`/`logRef` 相对本次运行目录解析. `sha256` 为原始日志的 SHA-256 小写十六进制值. 若命令返回非零退出码, 则执行器应在中止后续步骤前保存该退出码和起止时间.

## 独立验收的证据

按[测试规范](../../docs/Geex项目AI测试硬性规范.md)在执行前冻结计划文件的 candidateId/scope/scopeDigest/plannedInstanceIds, 对应候选摘要/原始范围相对路径/范围 SHA-256/实例 ID. manifest.json 的 planRef 指向该计划文件. 将原始范围中的操作与预期按[记录格式](schemas/practices-evidence.schema.json)映射到清单的 scopeRef. 对每个真实尝试用 [fromReceipts](test-practice-evidence.mjs) 汇集命令回执和原始断言, 再用 countCases 统计唯一实例和尝试. 失败历史及跨轮次问题单另行关联到复验记录.

在 manifest.json 的 independentReview 引用独立复核记录. discovery 逐套列出 expected/actual/skipped/logRef. versionMatch/versionRef 给出版本比对, unresolved/closures 关联缺陷和复测, visual/live 列出已检查的实例并由 visualRef/liveRef 引用证据. concurrent/deployment 分别记录并发与部署, specials 中逐项给出 PASS 的 evidenceRef 或 WAIVED 的 reason/confirmationRef. 验收者应对照业务证据确认这些观察.

~~~powershell
node scripts/testing/test-practice-evidence.mjs $runDirectory --write
node scripts/testing/test-practice-evidence.mjs $runDirectory
~~~

首次写入使用 --write 生成 gate-result.json. 复核时使用默认只读模式. 退出码 0 表示本次范围的检查满足要求. 含授权豁免时结论为 ADJUSTED. 缺失的必测项/证据错误/执行失败/未闭环缺陷均导致非零退出码.
