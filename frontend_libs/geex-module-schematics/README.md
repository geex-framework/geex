# @geexcode/geex-module-schematics

Use the project CLI from the repository root or a subdirectory. The CLI discovers one `server/<name>.Server` and `client/admin/ClientApp`. In a new project with the released packages, run `pnpm dlx @geexcode/geex-module-schematics@11.0.0 init` from the root. In a source checkout, install workspace dependencies first.

## Project commands

Run these from `client/admin/ClientApp` with the local CLI.

| Command | Observable result |
| --- | --- |
| `pnpm exec geex init` | Installs the frozen pnpm workspace and restores the server project. Prepare certificates and service containers with the host's workspace script. |
| `pnpm exec geex dev` | Starts the API, waits up to 120 seconds for a successful GraphQL query at the configured URL, then starts the admin UI. Stop with Ctrl+C. |
| `pnpm exec geex doctor` | Checks Node/.NET/pnpm/PowerShell, Docker and Compose, development certificate paths and the GraphQL endpoint. |
| `pnpm exec geex check` | Checks installed packages, the source module manifest and registry, validates operations, then compares generated output without writing it. |
| `pnpm exec geex check --write` | Regenerates the configured client outputs after module checks pass. Review the resulting diff. |
| `pnpm exec geex test` | Runs the host test project, builds the admin UI, then runs its Node suite or Angular tests in single-run mode. |

For `check`, `--schema <path-or-url>` replaces the one remote entry in `.graphqlrc.yml` while keeping local SDL, document globs and presets. Resolve a relative path from the invoking directory. Use the schema produced by the same host and module selection. Fix invalid source operations before regenerating. When the schema uses a development CA, make it available to Node via `NODE_EXTRA_CA_CERTS`.

The application test host drops collections on teardown. Before `test`, set `GeexCoreModuleOptions__ConnectionString` to a disposable database and configure isolated Redis and file storage. Check the command plan with `--dry-run` on init/dev/test.

The project commands support `--json`. The single stdout object contains `command`, `ok`, `dryRun` and `checks[]` with `id`, `ok` and `message`. Child build logs go to stderr. Exit codes are 0 for success, 1 for failed checks or execution and 2 for invalid arguments. A check failure is independent of compilation.

## Geex 11.0 migration and checks

A generated module records its contract in `.geex/business`. Keep the module name, project reference, module dependency and authorization attributes aligned with that contract. `geex check` follows the server action through the matching GraphQL operation and variable types, the registry imports, the lazy routes, the menu and the localized permission names. Use `canLeaveGeexEdit` on editor routes. A contract check reports the affected file or binding. It runs independently of the TypeScript and C# compilers.

Keep required fields separate for creation and editing. A blank optional field can be omitted when creating. Editing a clearable value sends `null` only when it changed. Preserve zero and false. The generated list uses `setPage` and opens an editor through `tabs.open`. The editor records the submitted snapshot with `draft.save`.

When changing templates, keep the recorded template name even if the installed module has a different name. Both sync and check resolve the recorded template. For near-operation generation, check compares executable operations and fragments in `.gql` and `.graphql` files with the sources loaded by Codegen. Local schema definitions remain separate. Review unlisted sources and obsolete clients, including the former `graphql/.generated` directory, before removing them. `check --write` refuses to write when unowned clients or invalid contracts remain. Re-run the read-only check with the same schema after regeneration. These changes require no database conversion.

## Source modules

Install Geex admin UI modules as **source** under `src/app/modules/<name>`.

```bash
pnpm geex add identity
pnpm geex sync identity
pnpm geex sync --all
```

- Default path: `src/app/modules`
- Refuses overwrite on `add` unless `--force`
- Overlay modules (including `identity`, `blob-storage`, `backups`, `approval-flows`, `favorites`, `mocking`) install/sync from `files/extensions/<name>` only (no blank scaffold merge)
- `sync` skips existing files unless `--force`
- `sync` without a name (or with `--all`) syncs every module in `.geex/modules.json`
- Add only independent workspaces or lists to `menuContribution`. Keep create, edit and detail routes in the module router. Open them from the list or the relevant business action. Apply the same rule to server-provided menus.
- Registers each module once in `module-registry.ts` and records it in `.geex/modules.json`. Keep the route, menu group and locale declarations in the registry. The installer recognizes the system configuration group or a group containing the identity menu spread. A missing anchor in an existing registry produces an error naming the declaration.
- Use the built-in template names `authentication` and `multi-tenant`. For a custom module the manifest records `blank`. An unknown or empty template in a sync entry produces an error before that module is written.
- `sync --force` replaces matching files. Review the application-specific changes before applying it. Run the host's GraphQL generation and build after syncing.
- Updates `templateVersion` / `syncedAt` on `sync`

Favorites contributes translations for the shared favorites components in the personal center and approval flow pages. See the [favorites integration guide](../../framework_modules/Geex.Extensions.Favorites/README.md). Add and sync use the recorded template to declare missing extension packages at the host’s Angular package version. Explicit dependencies are preserved. Run `pnpm install` and register the corresponding providers after installing a new extension.

## 内置模块升级

- 在 `authentication` 的注册页输入手机号和短信验证码, 邮箱为可选联系信息. 注册和认证都成功后, 页面沿用登录页的 OAuth 授权码流程. 已安装模块升级时, 将旧锁屏入口改为退出登录, 移除 `lock` 和 `register-result` 子路由及对应页面. 检查本地定制后再清理文件, `sync` 会保留宿主已有源码.
- `settings` 列表沿用宿主登录限制. 删除菜单上已失效的 `settings_query_settings` 字符串. 编辑按钮和两条编辑路由使用生成的 `AppPermission.settings_mutation_editSetting`.
- `approval-flows` 的流程分类页加载完成后用 `draft.bind` 记录分类列表, 通过 `draft.save` 保存. 路由通过 `canLeaveGeexEdit` 处理离开确认.

## 生成业务模块和追加字段

在已安装管理端依赖的 Geex 工程中, 把下列契约保存为工程根目录的 `contracts/inventory.json`. 将 `Acme` 换成 `server/Acme.Core` 对应的项目命名空间. 每个契约描述一个模块及其根实体. 模块名和实体名转为小驼峰后应能用作 TypeScript 变量. 实体名应避开生成的成员名, 如 `Edit`. 列表使用 `pi` 和 `ps` 分页, 筛选字段应避开 `Pi` 和 `Ps`. 当名称冲突时, 生成器在写入前报告冲突位置.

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
pnpm --dir client/admin/ClientApp geex generate contracts/inventory.json --dry-run
pnpm --dir client/admin/ClientApp geex generate contracts/inventory.json
```

首次生成时, CLI 注册 Core 工程引用和模块依赖, 写入实体及 Convention/创建和编辑请求/分页与详情查询/Mutation/权限, 并在管理端注册列表菜单/路由/操作文档和中英文文案. 在目标宿主启动后运行 `pnpm --dir client/admin/ClientApp exec geex check --write`, 再编译管理端. 列表/详情使用查询权限, 新建和编辑使用对应的独立权限. 模块语言包的 `permissionLabels` 向角色授权树提供组名和操作名, 键与 Schema 的 `AppPermission` 对应. 附加业务动作由项目按业务语义实现.

生成的独立编辑页使用 `EditPageLayoutComponent`. 新建和编辑分别读取模块语言包中的标题. 横向表单投影到卡片内, 返回和保存按钮由布局居中显示. 在自定义区添加带 `editActions` 的按钮可扩展同一操作区. 页面负责校验/权限/提交和返回.

| 声明 | 行为 |
| --- | --- |
| `type` | `string` / `int` / `decimal` / `bool`. 名称使用 PascalCase. |
| `create` | `required` 要求创建时赋值, `optional` 允许省略. |
| `edit` | 省略字段保留原值. `required` 在传入时校验非空, `clearable` 接受显式 `null`, `omit` 只在创建页输入. |
| `list` / `filter` | 控制列表列和查询条件. 模块至少有一个列表列/一个可筛选字段和一个可编辑字段. |

向 `fields` 末尾追加字段后执行同一命令. 将源契约和 `.geex/business/inventory.json` 一并提交. 生成器仅维护标记为 `geex:` 的字段区段, 项目在区段外维护业务逻辑. 当需要更新的区段有本地修改/锚点缺失或已有字段定义被改写时, 命令报告冲突, 本次操作不写入任何文件. 字段重命名/删除和存量数据迁移由项目显式处理. 新增必填字段时应先核对存量数据的取值来源.

每次编辑使用详情返回的 `revision`. 发生 HTTP 409 时保留用户输入, 重新读取最新记录供用户核对. 保存后从宿主重新查询版本. 生成器不会为已有集合补写版本值.
