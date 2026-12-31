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
- [生成运单](test-generated-module.ps1)在上述 npm 样例的 `shop` 下写入业务模块, 每次复跑使用新的 npm 结果目录. 新装商店核对短信可用且没有支付渠道, 从 10.1.1 升级的商店通过 `-WithPayments` 装配支付模块. 两者分别从[实际宿主](fixtures/generated/Program.cs)读取渠道和 Schema, 用安装的 CLI 生成模块并创建运单. 追加装卸口后重启, 用同一单号核对旧数据/版本冲突/装卸清单和自定义取件标签. 在 `summary.json` 查看运单回读, 在 `*-packages.json` 核对[还原的本地包和分析器](check-consumer-build.ps1).
- 运行 `-WithPayments` 时, 追加装卸口后的同一宿主先核对 Mocking 已启用且 `payments=true`. 运单员工保留查询/创建/编辑运单三项权限. 另一个员工仅获支付处理和查询权限, 通过 TestServer 在 Virtual 渠道预下单 12.34. 匿名客户端在[本地模拟收银台](../../framework_modules/Geex.Extensions.Mocking/README.md#模拟支付)确认成功后, 员工同步支付单并重新查询. 在 `payment.json` 对照收银台确认前后和支付单同步前后的金额及状态, 核对各次回读的单号一致, 同步结果和最终支付单的流水均与模拟回执一致, 可退金额为 12.34. 回执只保存标识的比对结果.
- 安装验证需要从公共源或本机缓存取得发行依赖. 候选包使用本轮产物, npm 保留源码清单的版本号, NuGet 使用本轮唯一的预发布版本. 检查范围为指定应用片段. 正式应用升级/站点构建和数据迁移另验. 这些入口不发布包.

[升级宿主](../../framework_modules/Geex.Upgrade.Tests/UpgradeHost.cs)为每个场景分配独立库, 在同一场景内保留数据并重启进程. `upgrade/` 下的回执包含启动拒绝的原因或启动后的读数. 修复归属后按原账号核对角色和未读消息. 支付核账后核对已退/在途/可退金额及请求号的使用范围. 这些用例会主动写入异常数据, 由 `test-server.ps1` 在本轮临时服务中运行.

PR 保留发现计划/执行摘要/命令回执/服务端逐例结果和浏览器 JUnit 及诊断. 在服务端 `results.jsonl` 中, `planIndex` 从 0 开始对应 `plan.json` 的 `tests` 数组. 同名项分别占用各自的位置, 延迟展开的数据行共享方法位置. 计划外结果的索引为 `null`, 核对会失败. 按 `summary.json` 的 `trxSha256` 和逐行的 `executionId` 可在本地 `run.trx` 找到参数/原始输出和异常详情. 逐例结果证明执行情况, 业务判据还要核对测试代码和实际回读.

在本地可从各轮结果目录查看完整日志和浏览器操作记录. 宿主用例保存的业务观察值位于 `api/cases/`, 会话回读单独写入 `session-cache-observation.json`. 下面的真实宿主和独立验收有额外前提.

Core/Extensions 通过 `TestsBase` 客户端 POST 到 `/graphql` 的请求和响应按单次测试写入 `api/graphql/*.jsonl`. 按方法名/请求起止时间和完成顺序查找身份类别/`UserClient` 指定的用户 ID/脱敏请求/HTTP 状态和响应. 多操作文档按 `operationName` 选择操作, 上传只读取 `operations` 部分. 无法解析或唯一选定操作时隐藏请求和响应正文. 这些本地文件可辅助核对业务 ID 与回读结果, 直接调用服务或使用其他 HTTP 客户端的用例仍需核对各自的记录. 对外分享前按[证据规范](../../docs/Geex项目AI测试硬性规范.md)复核内容.

## 真实宿主

使用两个已安装依赖的官方宿主和从模板生成的采购订单项目. 为每个项目分别提供根目录及该版本服务端导出的 GraphQL Schema.

~~~powershell
./scripts/testing/test-practices.ps1 -TemplateRoot $template -TemplateSchema $templateSchema -PlatformRoot $platform -PlatformSchema $platformSchema -PurchaseOrderRoot $purchaseOrder -PurchaseOrderSchema $purchaseOrderSchema
~~~

查看输出目录内的 hosts.json 和各步骤回执. geex check 对照已安装模板/清单/后端注册/前端路由/权限/操作来源和生成结果. 修复未归属的文档和生成文件后, 在宿主根目录执行 `pnpm --dir client/admin/ClientApp exec geex check --schema $schema --write`, 再运行只读检查及宿主的生产构建和业务测试. 选择有权和无权的角色验证操作结果.

每一步的 `<步骤名>.json` 可原样用作 [清单中的命令](schemas/practices-evidence.schema.json#/$defs/command) 和 `fromReceipts` 的输入. `workingDirectory` 是启动命令时的工作目录. `outputDirectory`/`commandRef`/`logRef` 相对本次运行目录解析. `sha256` 为原始日志的 SHA-256 小写十六进制值. 若命令返回非零退出码, 则执行器应在中止后续步骤前保存该退出码和起止时间.

## 技能一致性检查

项目升级时, 在管理端使用配套的 [`geex skills check`](../../frontend_libs/geex-module-schematics/README.md#geex-skills) 核对项目技能/清单和根 `AGENTS.md` 的托管段. 提供 `-TemplateRoot` 时, CLI 测试还会对照框架分发源核对完整模板. 单独回归时, 将 `GEEX_TEMPLATE_ROOT` 设为已安装依赖的模板根目录, 从框架根运行 `node --test frontend_libs/geex-module-schematics/test/skills.node-test.mjs`.

若个人也安装了同名技能, 可从框架根运行[只读检查](../../frontend_libs/geex-module-schematics/scripts/check-global-skills.mjs). 按目标版本选择一种来源.

~~~powershell
# 与当前框架源码比较
node frontend_libs/geex-module-schematics/scripts/check-global-skills.mjs

# 与已安装依赖的完整项目比较, 先执行该项目的 geex skills check
node frontend_libs/geex-module-schematics/scripts/check-global-skills.mjs --project $projectRoot
~~~

默认个人目录为 `$CODEX_HOME/skills`, 未设置时用 `$HOME/.codex/skills`. 可用 `--global <技能目录>` 指定其他位置. 检查覆盖选定来源的业务技能目录内的全部文件, 比较时统一 CRLF 和 LF. 独立的个人技能不参与比较.

一致时退出码为 0. 若项目检查失败, 则先按项目的版本和冲突提示处理. 若报告 `Missing` / `Changed` / `Extra`, 则按相对路径核对来源与个人定制, 同步后重跑同一命令. 两类失败均返回非零, 检查器不写入文件.

## 独立验收的证据

按[测试规范](../../docs/Geex项目AI测试硬性规范.md)在执行前冻结计划文件的 candidateId/scope/scopeDigest/plannedInstanceIds, 对应候选摘要/原始范围相对路径/范围 SHA-256/实例 ID. manifest.json 的 planRef 指向该计划文件. 将原始范围中的操作与预期按[记录格式](schemas/practices-evidence.schema.json)映射到清单的 scopeRef. 单例场景可用 [fromReceipts](practice-receipts.mjs) 汇集其命令回执和原始断言. 用 countCases 复算本次运行的唯一实例和尝试数. 失败历史及跨轮次问题单另行关联到复验记录.

在 manifest.json 的 independentReview 引用独立复核记录. discovery 逐套列出 expected/actual/skipped/logRef. versionMatch/versionRef 给出版本比对, unresolved/closures 关联缺陷和复测, visual/live 列出已检查的实例并由 visualRef/liveRef 引用证据. concurrent/deployment 分别记录并发与部署, specials 中逐项给出 PASS 的 evidenceRef 或 WAIVED 的 reason/confirmationRef. 验收者应对照业务证据确认这些观察.

~~~powershell
node scripts/testing/test-practice-evidence.mjs $runDirectory --write
node scripts/testing/test-practice-evidence.mjs $runDirectory
~~~

首次写入使用 --write 生成 gate-result.json. 复核时使用默认只读模式. 退出码 0 表示本次范围的检查满足要求. 含授权豁免时结论为 ADJUSTED. 缺失的必测项/证据错误/执行失败/未闭环缺陷均导致非零退出码.

### 跨批次汇审

当多个运行共同覆盖同一冻结候选时, 验收者应从仓库根目录使用 [同一检查器](test-practice-evidence.mjs) 的 `--stage` 模式. 在 `.test-evidence/<阶段目录>/` 建立下列文件. [固定样例](fixtures/practice-stage.mjs) 展示关联方式. 真实记录须取自执行前的计划及本次运行原件.

| 登记位置 | 内容 |
| --- | --- |
| `stage.json` | 阶段 runId / candidateId / scopeId / scope / scopeDigest / plannedInstanceIds / runIds / schemaRef / baselineRef / artifactIndexRef / independentReview. requiredSpecials 为原完整专项清单, adjustedSpecials 仅列已授权暂缓的专项, 无调整时用空数组. |
| 阶段 scope 和制品索引 | 按[原格式](schemas/practices-evidence.schema.json)登记完整范围和公共制品. expectedRef / implementationRef / confirmationRef 各按公共路径登记一次. 使用 `implementation.jsonl#实例ID` 时, 索引行应有对应 instanceId. 版本 / 依赖 / 配置 / 测试代码 / 数据集 / 复核凭据也在此索引. |
| `<runId>/plan.json` | 每批执行前按同一候选登记 runId / candidateId / scopeDigest / frozenAt / plannedInstanceIds / suites. 每条命令登记 name / invocationId / format / tests. 每个测试登记 instanceId / key. 重试保留实例 ID, 同批另用新的 invocationId. |
| `<runId>/manifest.json` | 使用原清单格式. planRef / artifactIndexRef / reportRef 指向本批文件, scopeRef / schemaRef / baselineRef / testCodeRef / dependenciesRef / configurationRef / datasetRef / independentReview 指向阶段文件. gateResultRef 固定为阶段目录中的 `gate-result.json`. |
| `<runId>/cases.jsonl` 和本批制品索引 | 每个计划内实例一行, scopeRef 为 `范围路径#实例ID`. 每次尝试保留原始结果和执行 ID. 本批制品按 artifactId 关联, 共享证据须能定位到对应实例及尝试. |

各制品的 path 相对所属目录. 若原件位于阶段目录旁的其他目录, 则制品应另填相对于 `.test-evidence/` 的 sourceDir. 批计划用 sourceDir 指定本批来源, 公共来源在 stage.json 的 sourceDirs 登记. 例如 `sourceDir: "server-core"` 和 `path: "run.trx"` 指向 `.test-evidence/server-core/run.trx`. 保留命令 / 日志 / 原生报告的同一来源.

[运行器读取规则](practice-receipts.mjs)按每批计划中的 format 区分. 下表的摘要为 UTF-8 字节的 SHA-256 小写十六进制值. 同名项需要在执行前确认唯一定位.

| format | key 和实际凭据 |
| --- | --- |
| trx | `JSON.stringify([testId, 完整含参数的测试名])` 的摘要. 在命令登记中另填 reportRef. 逐条保留 TRX 的 executionId / startTime / endTime / outcome, 外层非零退出码单独核对. |
| tap | `JSON.stringify([...父套件, 测试标题])` 的摘要. 读取回执 logRef 所指的 Node TAP, 包含以 Node 测试运行器驱动的浏览器用例. 采集器记录执行身份和命令时间内的实际起止时间. |
| vitest | Angular `ng test --watch=false --reporters=verbose` 的 `\|app\|` 行剥离 ANSI 后, 以 ` > ` 分隔完整标题路径. selector 保留从编译文件名到末级标题的原文, key 为 `JSON.stringify([编译文件名, ...父套件, 完整标题])` 的摘要. 在 scope.parameters 登记 selector 和 key. 保留结果符号 ✓ / × 和原始行号. |
| command | 一个独立场景的主体命令用 invocationId 作为 key. 多步骤时在 invocationIds 中列出所有回执, 用 fromReceipts 汇总. |
| prerequisite | 构建等前置命令的 tests 为空数组. 失败会阻止通过. |

~~~powershell
$checker = 'scripts/testing/test-practice-evidence.mjs'
node $checker $stageDirectory --stage --review-digest
~~~

若 Angular 的编译文件名发生变化, 则执行者应核实源文件 / 构建配置 / 同名消歧规则, 在下一次实跑前重新登记完整 selector 与 key, 并按[基线变更约定](../../docs/Geex项目AI测试硬性规范.md)核对受影响的执行范围. 同名标题不能代替完整路径.

独立验收者应先核实原始执行 / 版本 / 业务证据, 将复核输入摘要记为 inputDigest. 在 independentReview 指向的复核文件中登记 identity / independent / baselineId / versionMatch / versionRef / unresolved / concurrent / deployment / specials. 每个适用必测实例在 effectiveResults 显式指定 instanceId / runId / executionId, 对浏览器附 visualRef, 对浏览器和 API 附 liveRef. 每个失败在 closures 登记 failed / retested 执行 ID 和 reasonRef, 复测尝试用 retryOf 关联来源. 失败命令在 commandClosures 分别登记 failed / retested 的 runId 和 invocationId 及 reasonRef. 汇审按原始执行时间检查闭环. 将复核文件加入公共制品索引后执行下列命令.

~~~powershell
node $checker $stageDirectory --stage --write
node $checker $stageDirectory --stage
~~~

[阶段汇审](practice-stage.mjs)按完整适用清单去重, 分列有效结果 / 尝试总数 / 历史失败 / 唯一缺陷. 门禁未满足时退出 1, 输入或工具错误时退出 2. 有授权范围调整时判为 ADJUSTED. 本工具保持 fullProjectAcceptance 为 false. 阶段核对仍需独立责任人确认真实业务和交付范围.
