# Angular 库与模块模板

## 管理端开发实践

1. 当开发标准管理页面时, 开发者应优先复用 Geex 的页面基类/布局组件/业务组件及公共交互机制.
2. 当多个模块重复实现同一页面行为时, 开发者应先评估能否由现有公共组件或服务统一处理.
3. 当调用 GraphQL API 时, 开发者应优先使用与目标宿主 Schema 对应的强类型操作及生成类型.
4. 当多个入口执行同一业务操作时, 各入口应复用同一操作契约和结果处理逻辑.
5. 当提交编辑表单时, 页面应按后端契约区分未修改字段/主动清空和显式赋值.
6. 仅当服务端确认业务操作成功时, 页面才应按约定提示成功或跳转.
7. 当操作失败时, 页面应保留用户可继续使用的输入和操作上下文.
8. 当模块注册左侧菜单时, 开发者应只提供独立业务入口. 创建/编辑/详情等二级页面由列表或业务操作打开, 保留直接路由及各自的权限检查.
9. 当配置编辑页时, 开发者应向 `EditPageLayoutComponent` 传入 `form` 和 `saveAction`.
   - 当用户通过自定义控件修改数据时, 控件应将修改反馈到 Angular 表单的 `dirty` 状态.
   - 在异步保存期间, 编辑布局应锁定输入和操作区.
   - 当业务保存成功时, 路由编辑页应通过 `(saved)="onSaved()"` 刷新来源列表并关闭原编辑页.
10. 当配置编辑路由时, 开发者应使用 `canLeaveGeexEdit` 检查未保存的输入.

## 国际化

1. 当新增用户可见文案时, 开发者应在所属框架或业务模块的中英文词典中维护同名词条.
2. 当渲染页面或显示提示时, 开发者应按 [Geex I18N](geex-angular/README.md#i18n) 从当前 `I18N` 字典读取文案, 避免按 locale 分支选择硬编码文本.
   - 当新增词条时, 作者应在中英文包中使用相同的键路径和具名占位符.
   - 当组件缓存由文案生成的列或选项时, 作者应使用依赖当前词典的 `computed` 让文案随语言更新.
3. 当词条键固定时, 开发者应直接访问类型化的词条属性.
4. 仅当键由运行时数据决定时, 开发者才应在对应词典节点调用 `.get(key)`.
5. 当文案包含动态值时, 开发者应在各语言包中用相同的占位符表达完整句子.
6. 当修改公共交互文案时, 开发者应验证切换语言后同一页面再次触发操作所显示的文案.

## 标准页面

1. 当新增列表/详情/编辑页时, 开发者应使用[标准页面布局](geex-angular/README.md#standard-pages-in-v11)中对应的布局组件.
2. 对控制当前页内容的 Tab, 页面应通过 `#headerTab` 在页头下缘展示切换入口.
3. 独立列表应通过 `[selection]` 向公共布局绑定导出与批量操作共用的选择.
4. 对服务端分页的路由列表, 页面应通过 `loadPage(params)` 提供已提交条件下的分页结果.
5. 当筛选状态时, 页面应使用筛选栏中的下拉框.
6. 当同一基础表单用于弹窗新建和编辑时, 开发者应通过 `ModalComponentBase.configureForm` 设置原生弹窗操作区.

## 模板与代码生成

1. 当提供模块模板或业务示例时, 作者应采用该场景当前推荐的实现.
2. 当框架推荐的开发方式变化时, 开发者应同步调整对应模板及生成逻辑.
3. 当设计生成能力时, 开发者应明确哪些文件由工具持续生成, 哪些源码在首次生成后由业务项目维护.

## 业务项目技能

- 当调整业务项目技能时, 作者应在 [Schematics 的技能目录](geex-module-schematics/files/skills)维护技能及其配套资源.
- 当调整任务与技能的对应关系时, 作者应更新[分发清单](geex-module-schematics/files/skills/catalog.json).
- 当技能内容或对应关系变化时, 模板维护者应使用同一候选包的 [geex skills sync](geex-module-schematics/README.md#geex-skills) 重新生成完整项目模板的技能/清单和任务说明.
- 当验证模板时, 执行者应在生成的完整项目中运行 `geex skills check`.
- 若开发者另装同名个人技能, 则升级 Geex 时应按[技能一致性检查](../scripts/testing/practices.md#技能一致性检查)核对个人副本和目标版本.

## 定位源文件

- 修改公共组件或服务时, 开发者应从目标包的 `ng-package.json` 定位源入口.
- 修改公共组件或服务时, 开发者应从 `package.json` 的 `exports`/`typings`/`files` 核对可导入的 JavaScript 和类型.
- 核对 [Geex Angular](geex-angular/package.json) 构建产物时, 开发者应核对构建时执行的[插件和入口复制脚本](geex-angular/scripts/copy-plugin.cjs).
- 构建影响 `dist/` 时, 开发者应从源文件重新生成产物.
- 重新生成后, 开发者应检查 Git 差异, 区分 `geex-angular/dist` 的受跟踪产物和按[忽略规则](../.gitignore)处理的扩展包 `dist`.
- GraphQL 字段变化时, 开发者应分别核对库内的[手写操作](geex-extensions-favorites/src/graphql.ts)和模板中的[操作文档](geex-module-schematics/files/extensions/identity/graphql/user.operations.gql).
- 更新应用生成文件前, 开发者应从实际导入追到宿主的文档匹配规则/Schema 来源/生成命令.
- 更新应用生成文件时, 开发者应从源文档重新生成.
- 修改 [Schematics](geex-module-schematics/README.md) 后, 开发者应在隔离样例核对 `module-registry.ts` 和 `.geex/modules.json`.
- 修改 Schematics 后, 开发者应在隔离样例验证 `add` 的模块注册和依赖.
- 修改 Schematics 后, 开发者应在隔离样例验证 `sync` 的模板选择及本地修改保留情况.
- 覆盖既有宿主文件前, 开发者须确认覆盖范围.

## 选择验证入口

- 安装依赖时, 开发者应从仓库根用 PowerShell 7 按[包管理器版本](package.json)/[工作区清单](pnpm-workspace.yaml)和[锁文件](pnpm-lock.yaml)执行 `pnpm --dir frontend_libs install --frozen-lockfile`.
- 验证库包时, 执行者应按依赖顺序构建工作区依赖和目标包, 成功后再运行目标包的 `test`.
- 验证登录回跳/消息列表和审批待办的跨端行为时, 执行者应按[浏览器集成回归](../scripts/testing/browser/README.md)从实际消费页操作并核对服务端结果.
- 公共库变化时, 执行者应另查受影响的扩展包和宿主.
- 验证收藏 GraphQL 契约前, 执行者应将 `GEEX_FAVORITES_SCHEMA` 设为[本次后端导出的 Schema](../framework_modules/Geex.Extensions.Favorites/README.md) 的绝对路径.
- 缺少该变量时, 使用 `dist` 的[收藏测试](geex-extensions-favorites/tests/favorites.test.mjs)会跳过契约用例.
- 测试后, 执行者应核对该用例是否实际执行及其结果.

```powershell
$schema = $env:GEEX_FAVORITES_SCHEMA
if (-not $schema -or -not [IO.Path]::IsPathFullyQualified($schema) -or -not (Test-Path -LiteralPath $schema -PathType Leaf)) {
    throw '请将 GEEX_FAVORITES_SCHEMA 指向本次导出的 Schema 文件绝对路径'
}
pnpm --dir frontend_libs --filter '@geexcode/geex-extensions-favorites...' run build
if ($LASTEXITCODE) { throw '收藏包或依赖构建失败' }
pnpm --dir frontend_libs --filter '@geexcode/geex-extensions-favorites' test
if ($LASTEXITCODE) { throw '收藏包测试失败' }
```

- 验证备份页面时, 执行者应按[前端执行步骤](../scripts/testing/test-backups.ps1)构建 Backups 和 Messaging 及其依赖, 再执行 `build:page` 和测试.
- 核对[页面编译配置](geex-extensions-backups/tsconfig.page.json)时, 执行者应检查其直接引用的模板和各包产物.
- 验证模板安装或 CLI 时, 执行者应从 [Schematics 包](geex-module-schematics/package.json) 直接运行 `pnpm --dir frontend_libs --filter '@geexcode/geex-module-schematics' test` (JavaScript, 无单独构建步骤).
- 校验 SDK 和内置模板的全部 GraphQL 操作时, 执行者应在[扩展宿主](../framework_modules/AGENTS.md#两个测试宿主的执行顺序)运行前将 `GEEX_FAVORITES_TEST_EVIDENCE` 设为本次空证据目录的绝对路径. 当扩展组通过后, 执行者应将 `GEEX_FRAMEWORK_SCHEMA` 设为该目录下 `schema.graphql` 的绝对路径, 运行 Schematics 测试并核对实际校验的操作数. [契约用例](geex-module-schematics/test/practices.node-test.mjs)按模板生成类型提供应用侧 `PageInfo` 片段.
- 单独验证模拟和支付包的 Schema 契约时, 执行者应分别将 `GEEX_MOCKING_SCHEMA` 和 `GEEX_PAYMENTS_SCHEMA` 指向同版扩展宿主导出的文件.
- 验证发包内容时, 执行者应按[发布说明](RELEASING.md)在隔离检出中核对[发布脚本](release.ps1)枚举的非私有包.
- 使用会改写清单的 `Prepare` 后, 执行者应在构建完成后用 `Verify` 核对归档入口与版本.
- 发布前, 执行者须按[根约定](../AGENTS.md)核对授权.

## 框架实践一致性

当修改推荐实践或生成器时, 开发者应从仓库根运行 [一致性检查](../scripts/testing/test-practices.ps1). 该脚本构建 Angular 库并运行库和 CLI 的测试. PR 工作流使用此入口检查仓库自带的代码和模板.

当验证实际接入时, 执行者应指定已安装依赖的宿主根目录和该宿主导出的 Schema. `TemplateRoot` 使用正式模板, `PlatformRoot` 使用消费候选包的 Platform, `PurchaseOrderRoot` 使用按[采购单说明](../scripts/testing/fixtures/purchase-order/README.md)新生成的宿主. 每个根目录与同名前缀的 `Schema` 参数成对传入. 输出位于 `.test-evidence/<RunId>`. 执行脚本后, 开发者应按宿主说明验证实际构建和业务流程.
