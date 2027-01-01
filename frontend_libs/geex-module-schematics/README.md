# @geexcode/geex-module-schematics

Use the project CLI from the repository root or a subdirectory. The CLI discovers one `server/<name>.Server` and `client/admin/ClientApp`. In a new project with the released packages, run `pnpm dlx @geexcode/geex-module-schematics@11.0.1 init` from the root. In a source checkout, install workspace dependencies first.

## Project commands

Run these from `client/admin/ClientApp` with the local CLI.

| Command | Observable result |
| --- | --- |
| `pnpm exec geex init` | Creates a pnpm lockfile on first install and freezes an existing one. Builds local Geex workspace dependencies when present, then restores the server project. Commit the generated lockfile. Prepare certificates and service containers with the host's workspace script. |
| `pnpm exec geex dev` | Starts the API, waits up to 120 seconds for a successful GraphQL query at the configured URL, then starts the admin UI. Stop with Ctrl+C. |
| `pnpm exec geex doctor` | Checks Node/.NET/pnpm/PowerShell, Docker and Compose, development certificate paths and the GraphQL endpoint. |
| `pnpm exec geex check` | Checks installed packages, the source module manifest and registry, validates operations, then compares generated output without writing it. |
| `pnpm exec geex check --write` | Regenerates the configured client outputs after module and migration checks pass. Review the resulting diff. |
| `pnpm exec geex check --write --remove-obsolete` | Removes eligible v11 GraphQL leftovers after successful generation. Review `migration.obsolete` before opting in. |
| `pnpm exec geex test` | Runs the host test project, builds the admin UI, then runs its Node suite or Angular tests in single-run mode. |

For `check`, `--schema <path-or-url>` replaces the one remote entry in `.graphqlrc.yml` while keeping local SDL, document globs and presets. Resolve a relative path from the invoking directory. Use the schema produced by the same host and module selection. Fix invalid source operations before regenerating. When the schema uses a development CA, make it available to Node via `NODE_EXTRA_CA_CERTS`.

The application test host drops collections on teardown. Before `test`, set `GeexCoreModuleOptions__ConnectionString` to a disposable database and configure isolated Redis and file storage. Check the command plan with `--dry-run` on init/dev/test.

The project commands support `--json`. The single stdout object contains `command`, `ok`, `dryRun` and `checks[]` with `id`, `ok` and `message`. Child build logs go to stderr. Exit codes are 0 for success, 1 for failed checks or execution and 2 for invalid arguments. A check failure is independent of compilation.

## Geex skills

The v11 solution template includes six [project skills](files/skills/catalog.json). A fresh checkout already contains the instructions, references and scripts. [Codex discovers repository skills](https://learn.chatgpt.com/docs/build-skills) from `.agents/skills/` and loads the selected instructions on demand. The project’s `AGENTS.md` links each task to its local skill.

Run the following commands from `client/admin/ClientApp` with the CLI matching the project. For a Git repository without the admin package, use the matching release from its root, for example `pnpm dlx @geexcode/geex-module-schematics@11.0.1 skills init`.

| Command | Result |
| --- | --- |
| `pnpm exec geex skills init` | Adds missing skills and a marked section to the root `AGENTS.md`. Adopts identical files. A repeat run leaves a matching installation unchanged. |
| `pnpm exec geex skills check --json` | Reports the source and any missing, modified or outdated files without writing. Returns 1 on drift. |
| `pnpm exec geex skills sync --dry-run` | Previews updates after a version change. |
| `pnpm exec geex skills sync` | Updates managed files and the marked section. Removes retired managed files only if unchanged. |

Commit the project’s `.agents/skills/`, `.geex/skills.json` and `AGENTS.md` together. The manifest records the CLI package version or the Git commit and SHA-256 hashes of the managed text with LF line endings. For a `server/geex` submodule, first initialize it and align its HEAD with the parent index. Skills come from that commit, including when the framework checkout has local changes. An unavailable pinned source stops the command. Other projects use the files shipped in the CLI package.

Keep local workflows in separate skill directories and project-specific rules outside the `geex:skills` markers. If a managed file or the marked section was edited or deleted locally, review the reported paths, preserve custom instructions separately and restore the expected content before retrying. Resolve conflicting legacy links in existing project rules when migrating. All conflicts are checked before writing. The regular `geex sync` command manages application modules independently.

## Geex 11.0 migration and checks

Start with `pnpm exec geex check --json`. The CLI checks `src` and the module installation paths recorded in `.geex/modules.json` before contacting the API. Each `migration.obsolete` finding names a file and the migration action.

- For one tab per path, migrate `data: { singleton: true }` to `data: { tab: { reuse: "path" } }`. Review how the page identifies a tab before migrating a `false` setting. The CLI reports the file and line for manual review and leaves the router source intact.
- When upgrading from 11.0.1, update the [tab title template](../geex-angular/README.md#页签图标) and remove `data.pageIcon` on standard routes. Use `data.prefixIcon` for a custom menu icon or `data.suffixIcon` for a custom page type icon. Set both to `false` for text only.
- Check the server's `appsettings*.json` and deployment overrides. `Logging:Elasticsearch:AutoRegisterTemplate` defaults to `false` in v11 even with a `TemplateName`. Choose `true` if this host registers the template or `false` when the deployment manages it. A warning about implicit configuration does not rewrite the host.
- Replace old Blob requests with `geex.blobStorage` or `deleteBlobObject(ids: $ids)`. Read `code`, `name` and `isEnabled` from `TenantCheckResult`. Move shared notification subscriptions to `geex.messaging`.
- Review old login pages, layout resolvers, Blob routes and organization selectors manually. Migrate imports and custom operations before removing the retired files. The check recognizes the retired UI paths even after edits. This includes `lock.page.ts` and `register-result.page.ts` under `src/app/features/auth/pages` in projects without a module manifest. Move any retained custom page to its own route and update imports. A current GraphQL document and its generated client can keep their existing paths.
- Plain `--write` keeps these files. After checking consumers outside `src` and dynamically constructed paths, opt in with `pnpm exec geex check --write --remove-obsolete`. Only recognized original documents and clients with no detected references are eligible. Any manual finding blocks the entire cleanup. Codegen runs without the retiring inputs. The CLI rechecks the plan before writing, reports removed paths as `migration.removed` and leaves unrelated unowned clients for manual review. Use the same `--schema` for every step, rerun the read-only check and build the app.

A generated module records its contract in `.geex/business`. Keep the module name, project reference, module dependency and authorization attributes aligned with that contract. `geex check` follows the server action through the matching GraphQL operation and variable types, the registry imports, the lazy routes, the menu and the localized permission names. Use `canLeaveGeexEdit` on editor routes. A contract check reports the affected file or binding. It runs independently of the TypeScript and C# compilers.

Keep required fields separate for creation and editing. A blank optional field can be omitted when creating. Editing a clearable value sends `null` only when it changed. Preserve zero and false. The generated list implements `loadPage(params)` and opens an editor through `tabs.open`. The editor binds `[form]` and `[saveAction]` to the shared layout. It uses `form.getChanges(editable)` to build the edit request and `(saved)="onSaved()"` to refresh the originating list.

Generated C# references qualify framework types with `global::` so business names such as `BusinessException` and `GqlConfig` keep their meaning. When appending fields to an earlier module, the CLI upgrades matching validation sections. Reconcile any local changes inside a managed section before retrying. In project-owned code, qualify a conflicting reference explicitly, for example `global::Geex.Common.GeexCommonModule`. A field named `Get` uses the label `fields.get` in both languages.

When changing templates, keep the recorded template name even if the installed module has a different name. Both sync and check resolve the recorded template. For near-operation generation, check compares executable operations and fragments in `.gql` and `.graphql` files with the sources loaded by Codegen. Local schema definitions remain separate. Review unlisted sources and obsolete clients, including the former `graphql/.generated` directory, before removing them. `check --write` refuses to write when unowned clients or invalid contracts remain. Re-run the read-only check with the same schema after regeneration. These changes require no database conversion.

## Source modules

Geex installs admin UI modules as source under `src/app/modules/<name>`. Check `.geex/modules.json` for the installed name first. The complete v11 template already includes Identity and Favorites. From `client/admin/ClientApp`, sync either module by its installed name or sync all registered modules.

```bash
pnpm geex sync identity
pnpm geex sync favorites
pnpm geex sync --all
```

- Default path: `src/app/modules`. For a custom location, run `pnpm geex add purchases --path=src/app/plugins`. The registry resolves the module and lazy route relative to `module-registry.ts`. If an existing registration points elsewhere, align both imports with the directory in `.geex/modules.json` and run `geex check`.
- When installing source modules in different directories, install their dependencies first. Install `multi-tenant` before `authentication`, then install `authentication` and `blob-storage` before `identity`. Install `blob-storage` before `approval-flows`. Both add and sync resolve imports using the recorded template and path. When several installations use one template, the module named after the template identifies the dependency.
- If a dependency moves after installation, update existing imports to its new location. Sync preserves existing source files by default. After adding modules, run `pnpm geex check --write` to rebuild operations from the host schema and verify the application build.
- Choose a module name whose camel-case alias is a valid TypeScript binding in the registry. For example, `locale` conflicts with the parameter of `pickModuleI18n(locale)`. Check the alias reported by `add` before retrying.
- When `add` encounters a conflicting source file, the installer should refuse the operation without changing the project, even if the module's `index.ts` is missing. Use `--force` only after reviewing local changes.
- Overlay modules (including `identity`, `blob-storage`, `backups`, `approval-flows`, `favorites`, `mocking`) install/sync from `files/extensions/<name>` only (no blank scaffold merge)
- `sync` skips existing files unless `--force`
- `sync` without a name (or with `--all`) syncs every module in `.geex/modules.json`
- Add only independent workspaces or lists to `menuContribution`. Keep create, edit and detail routes in the module router. Open them from the list or the relevant business action. Apply the same rule to server-provided menus.
- Registers each module once in `module-registry.ts` and records it in `.geex/modules.json`. Keep the route, menu group and locale declarations in the registry. The installer recognizes the system configuration group or a group containing the identity menu spread. A missing anchor in an existing registry produces an error naming the declaration.
- For a first installation of Identity, run `pnpm geex add identity` after installing its dependencies.
- In a project that has yet to register Favorites, choose an alias on first installation. Run `pnpm geex add starred --template=favorites --path=src/app/plugins` and later `pnpm geex sync starred`. Keep `favorites` as the template in the manifest. The installation name selects the folder and registry binding. The template selects routes, menus, translations and dependencies.
- Favorites needs translations only in the registry. Authentication uses the dedicated `authenticationLoadChildren` export. A custom module without a matching template uses `blank`. An unknown or empty template in a sync entry produces an error before that module is written.
- `sync --force` replaces matching files. Review the application-specific changes before applying it. Run the host's GraphQL generation and build after syncing.
- Updates `templateVersion` / `syncedAt` on `sync`

Favorites contributes translations for the shared favorites components in the personal center and approval flow pages. See the [favorites integration guide](../../framework_modules/Geex.Extensions.Favorites/README.md). Add and sync use the recorded template to declare missing extension packages at the host’s Angular package version. Explicit dependencies are preserved. Register the corresponding providers after installing a new extension.

If `geex check` reports a missing extension dependency, run `pnpm exec geex sync <installed-name>` from `client/admin/ClientApp`. For an alias such as `starred`, use `starred` here. Run `pnpm install --no-frozen-lockfile` at the workspace root, review the changes to `package.json` and `pnpm-lock.yaml`, then rerun `pnpm exec geex check` in the client. `geex init` freezes an existing lockfile.

## 内置模块升级

- 先升级后端并检查匿名查询 [enabledModules](../geex-angular/README.md#module-discovery). 同步升级 Angular 核心库/多租户和身份扩展. 登录和身份模块仍需注册 `provideGeexMultiTenant()`. 宿主应将登录/注册/找回密码/关联账号/设置/授权树/顶栏中的租户显示条件统一为 `geex.multiTenant.enabled()`. 对照 [租户列表](files/extensions/multi-tenant/pages/multi-tenant-list.routes.ts)和[租户设置](files/extensions/settings/pages/settings-pages.routes.ts)补齐 `canMatch`. 保留原有权限守卫.
- 从 `@geexcode/geex-extensions-multi-tenant` 导入 `tenants` / `tenantImpact` / `tenantPermissionOptions` / `createTenant` / `editTenant` / `setTenantAvailability` 和 `tenantPermissions`. 这些接口由扩展包维护, 可在缺少租户类型的宿主上生成其余客户端. 移走自定义操作并核对导入后, 运行 `pnpm exec geex check --write --remove-obsolete`. 命令仅自动移除内容匹配且已无引用的旧模板文件. 定制过的 `multi-tenant/graphql/operations.gql` 和相应生成文件需手工核对.
- 当用户保存整组角色或用户直接授权时, 服务端应以提交的完整集合替换原授权. 在未装配多租户期间, 授权界面不展示历史租户权限. 此时保存其他授权也会清除未提交的租户权限. 重新装配模块后, 管理员需重新授予已清除的权限.

- 升级 `identity` 和 `messaging` 时, 将宿主的 Angular 库更新到含 `Geex.editDraft.noChanges` 的配套版本. 对照[差量保存示例](../geex-angular/README.md#saving-and-confirming-changes-in-1100)合并已安装的角色/用户/组织/消息编辑代码. 角色按名称与权限差量判断, 用户先排除无权分配的组织和角色, 组织比较名称, 消息先去除正文首尾空白. 若无可提交的更改, 则页面或弹窗应提示并保留当前输入. `sync` 默认保留宿主已有文件.
- `identity` 的编辑请求携带详情的 `revision`. 角色列表把同次查询的 `defaultRoleRevision` 与行版本一起提交给 `setRoleDefault`. 确认转移成员时, 把预览行的 `userId`/`revision` 映射成 `members` 中的 `id`/`revision`. 重读失败时保留原稿和刷新入口.
- `moveOrg` 提交源组织的 `id` 和 `revision`. 把父组织的 `id` 和 `code` 放在 `newParent` 中, 移到根级时显式传 `null`. 已安装模块更新宿主后重新生成客户端类型.
- `messaging` 的编辑/发送/删除保留管理端正文的版本. 收件箱使用每次投递的 `receipt` 确认已读. 消息创建与收款退款的成功动作在弹窗关闭后执行.
- `approval-flows` 回复征询时提交节点返回的 `pendingConsultationId` 作为 `consultationId`. 具备版本的关联对象传入 `associatedEntityRevision`. 自定义向导按[表单保护](../geex-angular/README.md#saving-and-confirming-changes-in-1100)接入路由和手动取消.
- 升级自定义列表时, 按 [V11 批量操作](../geex-angular/README.md#batch-operations-in-v11)将业务校验移到单行和多选共用的操作方法. 对照[角色列表](files/extensions/identity/pages/role/list.page.ts)提供单行和批量确认标题.
- 在 `authentication` 的注册页输入手机号和短信验证码, 邮箱为可选联系信息. 注册和认证都成功后, 页面沿用登录页的 OAuth 授权码流程. 已安装模块升级时, 将旧锁屏入口改为退出登录, 移除 `lock` 和 `register-result` 子路由及对应页面. 检查本地定制后再清理文件, `sync` 会保留宿主已有源码.
- 升级登录页和注册页时, 注入 `@geexcode/geex-angular` 的 `GeexAuthLogin`, 按[登录示例](../geex-angular/README.md#starting-an-oauth-login-in-v11)发起授权. 将 `authentication`/`authentication-wechat` 和 `geex-angular` 升级到配套版本.
- 当密码登录或关联失败时, 页面应调用 `PasswordLoginCaptcha.reload()` 重新查询当前策略. 旧验证码和输入随即失效. 若未能读取策略, 则组件仍要求验证码.
- 对支持 `__tenant` 深链的管理端, 按[租户恢复路由](../geex-angular/README.md#recovering-a-tenant-link)在根路由表首位加载 [TenantRecoveryPage](files/extensions/authentication/pages/tenant-recovery.page.ts). 将示例路径替换为实际安装目录. 同步升级核心库/授权和多租户扩展, 更新认证模块的中英文词典/内嵌选择器和 `multi-tenant/components/tenant-switcher`. 只在手选成功后结束恢复. 403/404/500 统一挂载[标准异常页](../geex-angular/README.md#exception-pages).
- `app-org-tree-select` 默认按当前筛选租户的可见组织返回编码数组. 在审批模板等业务引用中指定 `mode="reference"`, 只可选择当前用户直接加入的同租户组织, 返回单个 ID 和编码. 升级时同步更新 Identity 扩展/组织选择器/用户编辑控件和个人资料页. 用 `withOrgParents(visibleOrgs)` 将每个节点挂到同租户最近的可见祖先. 中间编码缺失时, 选择父级仍会查询分支内全部可见后代.
- 升级[组织列表](files/extensions/identity/pages/org/list.page.ts)时, 同步升级 Identity/Authentication/Messaging. 新建和改名成功后调用 `geex.identity.refreshAfterOrgSave(saved)`, 用回执中的 ID/编码/名称核对已同步的缓存. 删除成功/收到组织变更通知/手动重试时调用 `geex.identity.refreshAfterOrgSave()`. 若当前用户/组织树/用户缓存读取失败, 则[刷新方法](../geex-extensions-identity/src/identity.module.ts)应将错误交给调用方. 列表显示已保存提示和缓存重试入口, 重试只读数据.
- 自定义[认证模块](../geex-extensions-authentication/src/authentication.types.ts)时, 处理 `init(true, { userCacheOnly: true })`. 对已有有效会话, 该调用只需回读 `currentUser` 并将读取错误交给调用方. 当完整会话刷新和后台回读重叠时, 认证模块应以完整会话的结果为准.
- `settings` 列表沿用宿主登录限制. 删除菜单上已失效的 `settings_query_settings` 字符串. 编辑按钮和两条编辑路由使用生成的 `AppPermission.settings_mutation_editSetting`.
- `Json` 格式的字符串在编辑器中应带 JSON 引号, 例如 `"true"` 保存为字符串, `true` 保存为布尔值. `Text` 直接显示原文. 旧 `JsonArray` 字符串沿用转换预览.
- 当登录身份或租户切换时, 宿主应调用 `await geex.init(true)` 重新加载当前设置. 若结果中的 `settings` 为 `null`, 则宿主应在读取 `geex.settings.settings()` 前用 `geex.init()` 重试失败的模块. 同一身份和租户刷新失败时仍可读取最近一次成功的设置, 可调用 `geex.settings.init()` 重试.
- `blob-storage` 的 [SF 上传组件](files/extensions/blob-storage/widgets/upload/geex-upload.widget.ts)和[普通上传组件](files/extensions/blob-storage/components/upload/geex-upload.component.ts)共用响应路径. 例如自定义上传返回 `{ result: { file: { key, download } } }` 时, 设置 `valueEmitType: "file"` / `resReName: "result.file"` / `idReName: "result.file.key"` / `urlReName: "result.file.download"`. 表单保存 `file` 子对象, 回填时从该对象恢复标识和下载链接.
- 升级上传控件时, 同步 [附件列表逻辑](files/extensions/blob-storage/components/upload/blob-upload.ts)和两个组件. 自定义移除回调从 `file.id` 读取 Blob ID, `file.uid` 仅用于定位界面行. 同一字段只保留相同 Blob ID 的一个引用, 不同 ID 可以同名. 自定义响应请在保存的子对象中保留资源 ID, 以便回填后识别重复项和确认远端删除.
- `approval-flows` 的流程分类页通过原生 `FormControl` 绑定分类列表, 在 `saveAction` 中验证并提交完整列表. 路由通过 `canLeaveGeexEdit` 检查未保存的表单输入.

## 生成业务模块和追加字段

追加前, `generate` 会按现有宿主 Schema 校验业务目录的 `graphql/operations.gql` 及引用片段. 保留原操作名称/根字段/变量类型和参数绑定. 若操作缺失或与宿主不符, 则应先修复现有操作或选择对应的变更前 Schema. 校验失败时生成器保留原源码和清单.

在服务端实体的 `Edit` 方法中, 使用 `this.RequireRevision(request.Id, request.Revision)` 核对审阅对象和版本. 升级已生成的模块时, 在第一次修改字段前补齐该检查. 若多个记录仍使用初始空版本, 则服务端也应拒绝跨记录的请求.

列表和详情共用的 `Brief` 片段应选择 `id` 和 `revision`. 追加字段时, 生成器仅在原生成的 `Brief` 和 `Detail` 片段中迁移版本字段, 并在复核配置和读取方法仍匹配原模板时升级复核读取. 对已定制的操作, 将 `revision` 移入 `Brief` 后重新生成 GraphQL 客户端. 对已定制的编辑页, 按下述读取语义核对项目自己的方法.

普通复核使用 `readRecord`. 若旧记录的版本为空串, 则编辑页应按原版本比较. 若查询明确返回 `null`, 则编辑页应保留草稿并阻止继续写入. 当保存后留在编辑页并再次提交变更时, `readCommitted` 应先确认非空的已提交版本.

`geex generate` 默认只生成查询/创建/编辑及对应权限和页面. 删除/状态变更/批量操作由项目按业务契约实现, 生成器不持续维护这些入口.

在已安装管理端依赖的 Geex 工程中, 把下列契约保存为工程根目录的 `contracts/inventory.json`. 将 `Acme` 换成 `server/Acme.Core` 对应的项目命名空间. 每个契约描述一个模块及其根实体. 模块名和实体名转为小驼峰后应能用作 TypeScript 变量. 实体名应避开生成的成员名, 如 `Edit`. 筛选字段应避开列表的分页和排序参数 `Pi`/`Ps`/`Sort`. 列表展示字段应避开 Delon `STData` 的行状态和样式字段 `Checked`/`Disabled`/`Expand`/`ShowExpand`/`ClassName`. 例如业务字段 `Sort` 可以设置 `filter: false` 并在列表展示. 当名称冲突时, 生成器在写入前报告冲突位置.

模块名同时决定路由和词典键. 例如 `Inventory` 对应 `/inventory` 和 `Inventory`. 生成/安装和 `geex check` 检查 `app.routes.ts` 顶层及空路径下的静态路由, 也检查 `modules/core/i18n/{zh-CN,en-US}/index.ts` 导出词典的顶层键. `Dashboard` 与宿主重定向冲突, `Common` 会覆盖公共词条. 同名注释或其他非空路径下的子路由可保留. 运行时生成的配置需在宿主中另行核对.

同一宿主中的业务模块共享 GraphQL 操作名. 例如 `Inventory` 已用 `Product` 生成 `product`/`productById`/`createProduct`/`editProduct`, 则 `Catalog` 应使用不同的根实体名, 如 `CatalogItem`. 生成前和 `geex check` 都会对照 `.geex/business` 检查重名操作和类型. 生成器还会在预演和写入前检查 `client/admin/ClientApp/src` 下的 `.gql`/`.graphql` 文件. 若操作或片段与宿主中的同类名称冲突, 则生成器应报告冲突名称和来源文件, 保留原有注册表和业务文件.

请求字段应避开 C# record 自动生成的成员名 `Clone`/`EqualityContract`/`Equals`/`GetHashCode`/`PrintMembers`/`ToString`. 字段也不能与包含它的请求类型同名. 例如 `Product` 的 `EditProductRequest` 字段只有在 `edit: "omit"` 时才可使用. 首次生成和追加字段都在写入前检查冲突.

使用与生成前服务端和模块配置一致的完整 GraphQL Schema. `generate` 默认读取管理端 `.graphqlrc.yml` 中的服务地址. 若该地址与当前宿主不一致或服务未启动, 则开发者应通过 `--schema` 指定该版本导出的服务端 SDL 或可查询的宿主 URL. `generate` 的相对路径以工程根目录为基准. 示例使用已导出的 `contracts/host.graphql`.

预演和写入共用检查. 生成器应核对宿主查询/变更字段及实体/分页/输入/权限类型, 包括外部 SDK 使用的字段. 若无法读取 Schema 或发现异主重名, 则生成器应在写入前终止. 例如, 已启用支付时 `Payment` 会占用 `Query.payment`/`Mutation.createPayment`/`CreatePaymentRequest` 等名称, 首次生成时可将业务实体命名为 `CustomerPayment`.

生成的操作通过 `global::` 限定权限类型. 例如模块 `CreateOrder` 的实体为 `OrderPermission` 时, 创建方法和权限类型都叫 `CreateOrderPermission`. 请在 `.Authorize(...)` 中保留生成的完整类型名, 例如 `global::Acme.CreateOrder.Core.CreateOrderPermission.Create`.

当继续生成已有模块时, 生成器应核对业务清单/工程引用/模块登记和原操作的归属. 若宿主未暴露该模块原有的列表/详情/创建/编辑操作或契约不匹配, 则生成器应在写入前终止. 例如, 向 `Inventory` 追加字段前, 先启动已注册该模块且尚未追加字段的宿主. 使用离线 Schema 时, 重新导出这份宿主的 SDL, 用 `--schema` 指定新文件并重新预演.

字符串筛选支持普通文本直链. 在已有列表的 `routeParamsMappings` 中, 默认值为空字符串时保留 `default: ""`. 若要区分缺省和空字符串, 则按生成页的写法配置 `code: { position: "queryParams", default: null, type: "string" }`. 例如 `?code=00123` 保留前导零, 省略 `code` 时不筛选. 布尔值和数值沿用原有类型.

```json
{
  "project": "Acme",
  "module": "Inventory",
  "entity": "Product",
  "title": "产品",
  "fields": [
    { "name": "Name", "type": "string", "label": "名称", "create": "required", "edit": "required", "list": true, "filter": true },
    { "name": "Remark", "type": "string", "label": "备注", "create": "optional", "edit": "clearable", "list": false, "filter": false }
  ]
}
```

```powershell
pnpm --dir client/admin/ClientApp geex generate contracts/inventory.json --schema contracts/host.graphql --dry-run
pnpm --dir client/admin/ClientApp geex generate contracts/inventory.json --schema contracts/host.graphql
```

首次生成时, CLI 注册 Core 工程引用和模块依赖, 写入实体及 Convention/创建和编辑请求/分页与详情查询/Mutation/权限, 并在管理端注册列表菜单/路由/操作文档和中英文文案. 在目标宿主启动后运行 `pnpm --dir client/admin/ClientApp exec geex check --write`, 再编译管理端. 模块语言包的 `permissionLabels` 向角色授权树提供组名和操作名, 键与 Schema 的 `AppPermission` 对应. 附加业务动作由项目按业务语义实现.

当宿主 Core 通过 NuGet 引用 `Geex.Common` 时, 新模块的 `Geex.Analyzer` 应沿用同一版本声明. 使用集中版本管理时, 在项目的中央清单中为这两个包指定配套版本. 当 Core 直接引用 `server/geex` 下的 `Geex.Common.csproj` 时, 生成器应将同一份源码中的 `Geex.Analyzer.csproj` 作为编译器分析器引用. 已生成的项目由维护者在升级框架时同步修改引用.

生成路由沿用[用户页](files/extensions/identity/pages/user/user.routes.ts)的 `aclCanActivate` 和 `data.guard`. 列表和详情读取需要查询权限. 新建路由需要创建权限. 编辑路由通过 `mode: "allOf"` 同时要求查询和编辑权限.

`geex check` 核对标准守卫和旧路由工厂显式传入的 `AppPermission`. 当路由只要求一个权限时, `guard: AppPermission.inventory_query_product` 和 `guard: { role: [AppPermission.inventory_query_product] }` 等价. 使用对象形式时, `role` 和 `ability` 各自需要使用数组. 当编辑路由用同一组角色同时要求查询和编辑权限时, 请保留 `mode: "allOf"`.

对 C# 操作, CLI 核对权限属性中直接构造的键值, 如 `new("query_product")` 或 `new InventoryPermission("query_product")`. CLI 按同一条 `Field` 配置中的 `Authorize` 核对操作的权限绑定. 可以使用 `default(QueryProductRequest)!` 指定参数类型, 也可以在授权前添加字段说明. 若检查发现必要权限缺失或错绑, 则 `geex check --write` 应在生成客户端前报告错误并停止写入.

项目守卫(含旧模板的本地工厂)和动态计算的权限值需要人工核对. 同一路由的 `canActivate` 守卫需要全部通过. 当项目守卫已显式绑定全部必需权限时, `aclCanActivate` 可额外限制访问. CLI 在 `business.<模块名>` 的 `[WARN]` 消息中列出路由/权限成员或操作及所需权限. `--json` 输出中的对应项带有 `level: "warning"`. 仅有警告时, `--write` 仍可更新客户端. 请在宿主中用具有和缺少相应权限的账号验证实际访问结果.

生成的创建/编辑请求是独立的输入记录. GraphQL 查询和变更通过命名空间内的类型别名引用实体. 例如模块和实体都叫 `Product` 时, 已生成项目可在 `namespace Acme.Product.Core.Gql;` 下方添加 `using Product = global::Acme.Product.Core.Entities.Product;`. 保留 GraphQL 源码顶部的 `using Acme.Product.Core.Entities;` 以便调用 `uow.Create`. 追加字段时, CLI 保留这些区段外的源码.

生成器在列表和详情方法上显式声明 GraphQL 字段名. 若已有 `GetRequest` 模块的宿主暴露 `request` 和 `requestById`, 而 `operations.gql` 请求 `getRequest` 和 `getRequestById`, 先核对其他调用方对原字段的引用. 在 `Gql/GetRequest.Query.cs` 的列表和详情方法上分别添加 `[global::HotChocolate.GraphQLName("getRequest")]` 和 `[global::HotChocolate.GraphQLName("getRequestById")]`, 同步迁移受影响的操作. 重建并启动宿主后, 使用新 Schema 运行 `geex check --write` 并复查列表和详情. 这些方法声明由项目维护, 追加字段时 CLI 会保留现有声明.

当详情读取失败或返回的记录与路由 ID 不符时, 生成页应在原地址显示刷新和返回入口. 当用户点击刷新时, 路由应重试当前读取. 仅当查询成功且明确返回空记录时, 编辑器才按记录不存在处理. 升级已生成页面时, 引入 `EditLoadErrorComponent`, 在表单前用 `routeLoadFailed()` 判断失败状态, 将 `retry` 绑定到 `retryRouteLoad()`. 参见[编辑页示例](../geex-angular/README.md).

生成的编辑路由 `edit/:id` 用 `data.tab.reuse = "path"` 标识页签. 当同一记录的查询串或片段变化时, 编辑页应保留草稿. 对已生成的业务模块, 在现有路由的 `data` 中补入 `tab: { reuse: "path" }` 并保留权限和离开守卫, 再运行 `geex check`. 详情查询用 `errorPolicy: "none"`, 只有成功读取的详情才能作为表单初值.

当列表有独立查询权限时, 生成的编辑页应通过 `listPermission` 声明列表路由使用的查询权限. 迁移已有页面时, 在编辑类中补上 `protected override readonly listPermission = AppPermission.inventory_query_product;`, 用实际模块的查询权限替换示例值. 若列表与详情共用查询权限, 则编辑校验可复用 `this.can(this.listPermission)`. 对只允许新增的账号, 从无来源的编辑链接保存或取消后应返回宿主首页.

生成的列表页通过 `#headerAction` 提供有权限的新建入口. `form[filters]` 内的 `geex-filter-bar` 提供查询/重置. 生成的 `loadPage(params)` 用 `errorPolicy: "none"` 查询 `items` 和 `totalCount`. 请求失败时由列表基类清空旧行和选择并保留原页码. `list-page-layout` 通过 `[selection]` 共用表头本页勾选/跨页全选/清空选择和所选行 XLSX 导出.

独立编辑页使用 `EditPageLayoutComponent`, 布局默认在右下角的固定底栏显示保存和取消. `editActions` 用于同栏附加操作. 取消和页头右侧返回共用 `back` 事件. 页面负责校验/权限/提交和返回. 标准编辑页的保存和返回文案由布局从宿主公共词典或框架默认词典读取. 自定义操作可通过 `saveText` 或 `backText` 指定业务文案.

现有模块按[标准页面迁移说明](../geex-angular/README.md#standard-pages-in-v11)调整宿主维护的 HTML 和路由. `sync` 保留已有文件. 编辑页将操作名传给 `title`, 将已保存记录的名称传给 `recordName`. 页头按上级菜单 > 编辑操作 > 记录名排列, 末项作为标题. 生成的编辑页按顺序取非空字符串 `name`/`title` 和记录 ID. 保存期间由编辑布局锁定整张表单. 若保存成功后的导航被阻止, 则页面使用已保存的记录名和编辑校验规则, 再次提交时按记录 ID 执行编辑. 追加字段后, `pages/edit.page.ts` 的 `geex:recordName` 区段与首次生成的取值顺序一致. 对缺少此标记的旧页面, CLI 只在原位置匹配到原生成的默认标题时补上标记并更新标题, 手工定制的标题由项目维护. 有详情路由时通过 `recordUrl` 链接到详情. 对照[审批事项](files/extensions/approval-flows/pages/inbox/list.page.html)接入扩展筛选和状态 Tab, 对照[审批详情](files/extensions/approval-flows/pages/inbox/detail.page.html)接入浮动进度栏. 简单表单参见[租户编辑](files/extensions/multi-tenant/components/tenant-edit/tenant-edit.component.html).

| 声明 | 行为 |
| --- | --- |
| `type` | `string` / `int` / `decimal` / `bool`. 名称使用 PascalCase. |
| `create` | `required` 要求创建时赋值, `optional` 允许省略. |
| `edit` | 省略字段保留原值. `required` 在传入时校验非空, `clearable` 接受显式 `null`, `omit` 只在创建页输入. |
| `list` / `filter` | 控制列表列和查询条件. 模块至少有一个列表列/一个可筛选字段和一个可编辑字段. |

生成器省略列的 `width`, 由 [`list-page-layout`](../geex-angular/README.md#standard-pages-in-v11) 按表头和当前页可见内容计算列宽. 若首个展示字段是字符串, 则生成器在左侧固定该列. 表头与内容同向对齐. `string` 列左对齐, `bool` 列居中, `int` 和 `decimal` 列右对齐并保留原始显示格式.

生成器为布尔列设置 `type: "yn"`. 筛选和 XLSX 导出使用当前语言的肯定/否定标签. 若字段可空, 则表格与导出应将空值显示为空白.

当追加 `list: true` 的字段时, 生成器应将与旧版原始模板完全一致的 `geex:columns` 区段升级为当前写法. 若区段内已有自定义宽度或格式, 则生成器应提示核对 `pages/list.page.ts` 中的该区段. 将自定义业务列放在 `// </geex:columns>` 后. 需要固定宽度时, 可在自定义列上显式指定 `width`.

向 `fields` 末尾追加字段后执行同一命令. 将源契约和 `.geex/business/inventory.json` 一并提交. 生成器仅维护标记为 `geex:` 的字段区段, 项目在区段外维护业务逻辑. 当需要更新的区段有本地修改/锚点缺失或已有字段定义被改写时, 命令报告冲突, 本次操作不写入任何文件. 字段重命名/删除和存量数据迁移由项目显式处理. 新增必填字段时应先核对存量数据的取值来源.

追加时用 `--schema` 指定变更前宿主导出的 Schema. CLI 按原登记核对创建/编辑/查询输入的字段类型与可空性, 包括编辑的 `id: String!` 和 `revision: String!`. 额外的可选输入可以保留. 若宿主要求页面未提供的必填输入或原输入不匹配, 则 CLI 应在写入前报告字段位置. 先核对宿主版本和已登记契约, 再重新预演.

若编辑目标已不存在, 则生成的编辑方法抛出 `GeexExceptionType.NotFound` 对应的 `BusinessException`. 已生成的模块在 `Gql/<Entity>.Mutation.cs` 中按 ID 查询记录, 在调用实体的 `Edit` 前处理空结果.

生成页用 `this.mutation.run(document, variables, confirmed)` 提交新增和编辑. 标准编辑页和表单弹窗由框架管理草稿. 若普通新增结果未确认, 则再次保存时框架应先请操作人核实是否已创建. 确认未创建后仍需主动保存. 追加字段时生成器保留已有保存逻辑. 升级已有模块时, 请在 `pages/edit.page.ts` 移除末尾的草稿参数, 参见[草稿核对](../geex-angular/README.md#saving-and-confirming-changes-in-1100).

生成页在编辑权限检查后调用 `form.getChanges(editable)`. 若差量为空, 则保存函数应提示 `I18N.Geex.editDraft.noChanges` 并返回 `false`. 此时保留下一次实际编辑所需的版本回读标记. 创建操作仍使用创建契约. 保存和冲突复核应共用同一个可编辑字段转换函数.

在 `editReview` 中配置 `project: editable`. 用 `labels` 按可编辑字段逐个取文案, 例如 `labels: () => ({ name: this.labels.fields.name })`. 当追加字段时, CLI 应同步 `geex:reviewLabels` 区段. 旧页面的默认 `editReview` 可随追加自动迁移. 已定制的复核逻辑由项目按上述方式迁移, 自定义字段的标签放在该区段外.

存量记录没有版本时, 首次详情中的 `revision` 为 `""`. 第一次编辑应原样提交这个空串和原记录 ID. 当更新事务提交后, 数据库应写入非空版本. 若仍按原空串提交, 则服务端应报告冲突.

已有项目请将生成实体和业务扩展对私有 `CheckRevision` 的调用改为 `this.RequireRevision(request.Id, request.Revision)`, 删除私有校验方法. 在生成页和自定义动作中用 `revision === undefined` 判断 `revisionForEdit` 是否取版失败. 保留保存成功后对已提交版本的非空检查.

首次编辑提交详情加载时的 `revision`. 创建和编辑的响应可能早于事务提交, 其中的版本可能为空或仍是旧值. 写入成功后页面保留返回的记录和 ID. 只有留在同一页再次提交有效差量时, 才按 ID 跳过缓存读取最新详情. 若记录与上次写入返回的详情在版本以外的字段上保持一致, 页面才使用回读的版本继续编辑. 正常保存并退出无需额外查询权限.

当 `revisionForEdit` 回读发现内容变化时, 生成页应将回调收到的详情作为 `rejectEdit` 的第四个参数供首次复核使用. 已有页面可按 [Angular 编辑页示例](../geex-angular/README.md#saving-and-confirming-changes-in-1100) 更新回调. 若服务端拒绝了写入, 则页面应重新查询冲突详情.

若回读失败/记录不存在/版本为空, 则页面应保留输入并停止提交. 若回读发现字段已变化或收到版本冲突, 则编辑页应通过 `rejectEdit` 登记当前表单. 当生成页收到所声明的 `changeTypes` 通知时, 页面应按 `editReview` 回读并核对目标. [统一交互](../../docs/并发写入.md#冲突后的统一交互)在同一弹窗展示原值/最新值/草稿及可用选项. 仅当操作人明确允许本次覆盖时, 页面才可保留本人改过的字段并绑定所比较的版本. 下次主动保存仍需核对该版本. 当用户选择"暂不刷新"时, 页面应保留草稿和独立刷新入口. 当用户再次保存旧稿时, `editConflict.retry` 应只重新核对数据. 当确认刷新且回读同一记录成功时, 页面应重建表单供重新填写. 已生成页面需同步更新 `@geexcode/geex-angular`/消息模块和生成器, 在列表和编辑页声明 `changeTypes`, 在编辑页提供 `editReview`, 并在布局绑定 `[conflict]="editConflict"`. 审批模块的两个表单保存操作都要重新生成带流程 `revision` 的操作类型.

已生成模块的 `pages/edit.page.ts` 在字段区段外由项目维护. 升级时对照新生成的页面, 在 `showRecord` 中通过 `rememberSaved` 记住成功写入的详情. 在编辑分支中先检查差量, 再调用 `revisionForEdit`, 回读完成后复核表单与当前权限, 用同一份差量和 `id`/`revision` 组装请求. 其他带版本的业务动作按各自的契约提交原审阅版本. 生成器不会为已有集合补写版本值.
