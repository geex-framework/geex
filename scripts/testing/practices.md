# 最佳实践验证

在仓库根目录用 PowerShell 7 执行. 使用 Node 22 或更新版本及 pnpm 10.14, 从前端锁文件安装依赖.

~~~powershell
pnpm --dir frontend_libs install --frozen-lockfile
./scripts/testing/test-practices.ps1
~~~

该命令构建 Angular 库, 执行列表/编辑/标签/变更检测/生成器和证据检查的回归用例. [PR 工作流](../../.github/workflows/practices.yml)使用同一入口. 缺少私有宿主时, 检查范围限于公共仓库.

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
