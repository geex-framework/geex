# @geexcode/geex-angular

For Geex 11 applications, run [`pnpm exec geex check`](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli) from the admin project after editing GraphQL operations. Use `--write` to regenerate the client, then build the host. For request-level diagnostics correlate the operation name and trace ID with [Geex.Data](https://docs.geexcode.com/docs/main/advanced/extensions/logging#operation-diagnostics).

The esbuild plugin resolves `.gql` imports to generated `.gql.ts` files using the host's TypeScript paths. In Geex 11, replace custom plugin copies with `module.exports = require("@geexcode/geex-angular/esbuild/gql-redirect.plugin");` and remove the `autoGqlGen` option. Use `pnpm exec geex check --write` before building. The plugin leaves the GraphQL configuration unchanged.

Geex Angular **Core**: headless signal modules + **Delon page bases**.

Delon / ng-zorro are **required peer dependencies** (not an optional side package). Align versions with the admin template (Delon / ng-zorro 20.x).

## Install

```bash
npm install @geexcode/geex-angular
```

Peers (excerpt): `@angular/*`, `@delon/abc|acl|form|theme|util`, `ng-zorro-antd`, `apollo-angular`, `extract-files`, `graphql`, `graphql-ws`, `kiwi-intl`, `rxjs`.

## Providers

```ts
import {
  provideGeexApollo, provideGeexCommon, provideGeexDelonBase, provideGeexHttp,
  provideGeexI18n, provideGeexMenus, provideGeexStartup, loadEnvironmentOverrides,
} from "@geexcode/geex-angular";

await loadEnvironmentOverrides(environment);
bootstrapApplication(AppComponent, {
  providers: [
    provideGeexCommon(),
    provideGeexHttp({ apiBaseUrl: environment.api.baseUrl }),
    provideGeexI18n(i18nPacks),
    provideGeexMenus(defaultMenus),
    provideGeexStartup({ oauth: { getConfig: () => environment.auth.geex } }),
    provideGeexDelonBase({ appPermission: AppPermission }),
    provideGeexApollo({
      baseUrl: environment.api.baseUrl,
      possibleTypes: introspection.possibleTypes,
    }),
    // Add the providers for the host's installed extensions here.
  ],
});
```

In 11.0, migrate `provideGeex` calls to `provideGeexCommon`. Register HTTP, localization, startup and Apollo once. Remove duplicate interceptors, translation aliases, startup initializers and local copies of list layouts. The host supplies business dictionaries, menus, the OAuth configuration for its client, routes and the generated permission type. Interceptors use the configured login path. The default Apollo link supports multipart uploads.

## I18N

宿主在启动时注册一次 `provideGeexI18n(i18nPacks)`. 模块在 `i18n/zh-CN.ts` 和 `i18n/en-US.ts` 中提供同名词条, 由 `module-registry.ts` 汇入宿主的 `"zh-cn"` 和 `"en-us"` 语言包. 宿主通过声明合并扩展 `GeexI18n`, 让编辑器能检查词条路径. `GeexI18nService.use(lang)` 负责切换语言.

页面和提示统一从 `I18N` 读取文案. 继承 `BusinessComponentBase` 的页面使用 `this.I18N`, 模板直接使用 `I18N`. 独立组件和服务使用 `readonly I18N = inject(GEEX_I18N)`. 在 Angular 注入上下文之外, 从 `@geexcode/geex-angular` 导入 `I18N`.

| 场景 | 写法 |
| --- | --- |
| 固定键 | `this.I18N.Common.list.refresh` |
| 运行时才确定的键 | `this.I18N.permissions.get(permissionName)` |
| 带参数的完整句子 | `this.I18N.Geex.editDraft.unsavedTitle.replaceAll("{page}", () => page)` |
| 模块自定义确认标题 | `new GeexEditDraft<FormValue>(() => this.I18N.ApprovalFlows.unsavedLeaveConfirm)` |

保存字典根引用, 在显示提示时再读取词条. 这样缓存的标签页也能在下一次操作时使用新语言. 文案的语序由各语言包中的完整句子决定. 业务代码应避免按 locale 分支选择文案, 也应避免直接使用 `TranslateService` / `translate` 管道 / `fanyi()` 取词.

列定义等派生数据用 `computed(() => [{ title: this.I18N.Common.list.refresh }])` 读取当前词条. 需要简写模块前缀时使用 getter, 例如 `get labels() { return this.I18N.ApprovalFlows; }`. 这样语言切换和运行时合并词条都会使派生数据重新计算. 菜单配置的 `i18n` 填词条路径, `text` 是菜单数据要求的默认值. 枚举值/权限码和 GraphQL 变量保留原始值, 在渲染时翻译对应标签.

升级宿主时, 在应用和需要框架提示的独立测试中注册 `provideGeexI18n(packs)`. 个人中心入口的 `GEEX_PROFILE_LABEL` 和 `GEEX_EXCEPTION_403_PROFILE_LABEL` 仅用于显式覆盖, 使用 `inject(token, { optional: true }) ?? this.I18N.Common.menu.profile` 读取. `GEEX_HTTP_STATUS_MESSAGES` 仅提供宿主显式覆盖的状态码, 其余状态码由拦截器读取 `I18N.Geex.http.status`.

`ListPageLayoutComponent` 通过 `I18N.Geex.pagination` 显示分页范围和总数. 直接使用 Delon `st` 时, 通过 `[page]="{ total: I18N.Geex.pagination }"` 绑定当前词条. 分页文案保留 Delon 规定的 `{{range[0]}}` / `{{range[1]}}` / `{{total}}` 占位符.

框架随包提供 `Geex` 下的中英文默认值, 包括草稿/会话/批量操作和 HTTP 提示. 宿主可在对应语言包中仅覆盖所需的键. 例如下列配置只改中文保存提示, 其余词条继续使用默认值.

```ts
provideGeexI18n({
  "zh-cn": { ...zhCN, Geex: { editDraft: { saving: "正在同步, 请稍候." } } },
  "en-us": enUS,
})
```

单独测试 `GeexEditDraft` 时, 将 `provideGeexI18n(i18nPacks)` 加入 TestBed 的 providers. 验证文案前, 通过 `TestBed.inject(GeexI18nService).use("en-us")` 选定语言.

## Apollo cache policy

`provideGeexApollo` defaults `query.fetchPolicy` to `no-cache`: each query reads from the network without writing its result to the Apollo cache. `watchQuery` defaults to `cache-first`. Callers can override either policy per operation.

Mutation operations use `errorPolicy: "none"`. A response containing GraphQL errors rejects the write even when it includes data. Queries and watched queries default to `"ignore"`. Request `"none"` on a query that needs a complete result. See the [BlobStorage contract](https://github.com/geex-framework/geex/blob/main/framework_modules/Geex.Extensions.BlobStorage/README.md) for attachment lookup and reuse.

## Saving and confirming changes in 11.0.0

Bind each routed editor to its draft. The edit form can use `this.bindForm(form)` on `RoutedEditComponent`. A standalone editor can bind a `GeexEditDraft` to a reader that includes selections outside the form. Connect the save button to `draft.pending()`. Use `GeexMutation` for each independently pending operation.

```ts
await this.draft.save(async (value, original) => {
  const changes = changedFields(toEditInput(original), toEditInput(value));
  const request = { id, ...changes };
  const saved = await this.mutation.run(editUser, { request }, data => data.editUser?.id === id);
  return !!saved;
}, this.fallbackUrl);
```

Replace `back(true)` and manual pristine resets with `draft.save`. Return true only after confirming the operation. When a create succeeds, retain its ID for any subsequent edit. A successful response moves the baseline to the submitted snapshot. Newer input stays dirty. A background save refreshes the originating list without taking focus. Rebinding a form invalidates the previous completion. A failed save preserves the baseline and permits another attempt.

Pass snapshots of editable fields in their API representation. Omitted or `undefined` fields stay unchanged. Use `null` for clearable scalars, `[]` for an empty collection and literal `false` or `0` to set those values. Success depends on the operation contract. For example, disabling a tenant returns `false`.

When an installed module owns the operation and its local state, pass its typed method to the same `run` method. Use a callback so duplicate clicks cannot start another request. A rejected request or an unconfirmed result returns `undefined`. Check for `undefined` explicitly when `false` or `0` can be a valid result.

```ts
const marked = await this.mutation.run(() => geex.messaging.markMessagesRead(ids, userId), ok => ok === true);
if (marked === undefined) return;
await this.refresh();
```

Use `mutation.openForm({ nzTitle, nzContent, submit })` for a modal form. The async `submit` callback validates the form and calls `mutation.run`. Resolve to `true` to close the dialog or `false` to keep the input and release the submit button for retry.

The former string-based batch API has been removed. Use a generated document with `ids` and optionally `remark`. A single row and the current selection share the same mutation and confirmation rule.

```ts
delete(row?: RoleBrief) {
  return this.batchOperation("delete", deleteRole, data => data.deleteRole === true, {
    rows: row ? [row] : undefined,
  });
}
```

For mutations that report an affected count, confirm with `(data, count) => Number(data.deleteTodoItem) === count`. A cancelled dialog or an unconfirmed result preserves the selection. A confirmed operation clears the selection and refreshes the list.

## Routed lists and editors in 11.0.0

When a user applies filters, call `search()` to start at page 1. Use `refresh()` to reload the current page. Pass the original route parameters and the typed offset page to `this.setPage(params, result)`. The list ignores responses for an earlier route and clears selection as it installs new rows. Missing items produce an empty page. `ListPageLayoutComponent` projects filters once, in the header or the card according to `filtersInHeader`.

In `RoutedEditComponent<Params, Detail, FormValue>`, declare the form input independently of query results. Computed totals can stay in `Detail`. Call `this.bindForm(form)` once after loading or resetting controls. It captures an independent baseline for nested lines and attachments. Normalize both snapshots before calling `changedFields`. Use `draft.save` for the entire save lifecycle.

For a routed editor, import `EditPageLayoutComponent` and give the page a localized title for the current action. Project the horizontal form into the card. Use `editActions` for actions such as resetting a setting. Use `[fixedActions]="true"` for long approval forms. The page owns validation, permissions, submission and navigation.

~~~html
<edit-page-layout [title]="title()!" [saving]="draft.pending()" [disabled]="entityForm.invalid"
                  [showSave]="canSave()" (back)="close()" (save)="save()">
  <form nz-form nzLayout="horizontal" [formGroup]="entityForm" (ngSubmit)="save()">
    <nz-form-item>
      <nz-form-label nzRequired>Name</nz-form-label>
      <nz-form-control><input nz-input formControlName="name" /></nz-form-control>
    </nz-form-item>
  </form>
</edit-page-layout>
~~~

## Delon surface

| Export | Role |
|--------|------|
| `BusinessComponentBase` / `RoutedComponent` / `RoutedListComponent` / `RoutedEditComponent` | Page bases (Template Method hooks for override) |
| `ModalComponentBase` / `TreeTableComponentBase` | Modal / tree-table bases |
| `GeexRouter` / `GeexReuseTabStrategy` | Router + reuse-tab harden |
| `ListPageLayoutComponent` | Generic list layout |
| `rison` | Query-param encoding |
| `GEEX_*` tokens | Host i18n / permission / HTTP injection |

Override: subclass `protected` hooks (`handleRouteReload`, `onTableSort`, `filterBatchIds`, `afterClose`, `getNodeKey`, ...). No Page-Token ladder.

### Extension contracts in 11.0

- Import `Tenant` from `@geexcode/geex-extensions-multi-tenant`. Register authorization guards from the authorization package.
- Use `passwordDigest` at each password request boundary, including creation, registration, login, linking, reset and change. Pass the original text exactly once. This preserves the existing server representation.
- For attachments, register `provideGeexBlobStorage()` and call `attachBlob(geex.blobStorage, file, fileName, storageType)`. For an explicit new upload call `geex.blobStorage.create`. Use the extension's typed `list` and `delete` methods. Remove host-owned Blob documents, document tokens and duplicated upload queries. Unbinding an attachment alone keeps the object.
- Register the payments provider and use `geex.payments` for the list, refunds and state transitions. Check the operation's client serial number and expected state before updating the page.
- Business-specific operations remain in the owning module's GraphQL source. Generate each document with its result and variable types. Remove duplicate host queries, handwritten Apollo type arguments and generated files whose source has been retired. A source sync preserves independent files, so review these deletions explicitly.

## Host-only (not in Core)

- Host and module [I18N](#i18n) entries, including permission labels
- `environment` values and generated `introspection.possibleTypes`
- optional `clearHistory` via `GEEX_AFTER_LOGIN_NAVIGATE`
- peer `extract-files` installed in host (used by Core default upload link)
- full-page `LayoutBasic` / `LayoutAuth` assembly (logo / watermark / PDF)

Business UI (`modules/*`) and identity widgets stay in the app source.

## 标签路由

左侧菜单只列独立业务入口. 例如任务管理对应 `/todo`, 新增和编辑由列表操作打开 `/todo/edit` 和 `/todo/edit/:id`. 详情页从记录进入. 路由及操作权限仍按各自的业务契约定义. 服务端配置菜单时沿用相同原则.

`provideGeexDelonBase` 提供共享标签策略. 精确对应菜单的页面默认按实际path复用, 其他页面默认full. 页面可用 `data.tab` 覆盖:

```ts
provideGeexDelonBase({
  reuseTab: { defaults: { menu: "path", other: "full" }, max: 10,
    excludes: [/\/authentication/, /\/exception/] },
});

const routes: GeexRoutes = [
  { path: "org", component: OrgPage },
  { path: "edit/:id", component: EditPage, canDeactivate: [canLeaveGeexEdit] },
  { path: "details/:id", component: DetailsPage,
    data: { tab: { reuse: "query", queryKeys: ["version"] } } },
];
```

| reuse | 匹配规则 |
| --- | --- |
| none | 当前临时标签, 成功离开后移除并销毁组件 |
| path | 实际路径, 包括不同的路径参数值 |
| query | 实际路径和queryKeys; 省略queryKeys时包含所有查询参数 |
| full | 实际路径/所有查询参数/fragment |

查询参数名称排序后生成标签key, 完整URL独立记录最近一次成功导航. 菜单默认规则只作用于精确菜单目标, 编辑/详情子路径按各自规则处理.

布局接入 `GeexTabMenuDirective` 和 `GeexTabsDirective`:

```html
<layout-default-nav geexTabMenu></layout-default-nav>
<reuse-tab geexTabs #tabs></reuse-tab>
<router-outlet (activate)="tabs.activate($event)" (attach)="tabs.activate($event)"></router-outlet>
```

```ts
await this.tabs.open(["/identity/user/edit", user.id]);
```

`open`记录来源完整URL到history.state. `closeCurrent`在守卫允许并成功返回后移除当前标签, `refreshOrigin`使来源页面重新加载. 直接访问没有来源的页面时使用fallbackUrl. `openMenu`的纯路径入口恢复已有标签最新URL, 传入query/fragment时使用指定地址. 普通Router导航及浏览器前进/后退按请求地址执行.

在标签栏使用 `<reuse-tab geexTabs>`. 编辑页路由配置 `canDeactivate: [canLeaveGeexEdit]`. 使用 `urlUpdateStrategy: "deferred"` 和 `canceledNavigationResolution: "computed"` 保持取消导航时的地址一致.

- 切换可复用标签时, 框架保留草稿. 关闭未修改的后台标签时, 当前页面保持不变.
- 关闭有未保存更改的后台标签时, 框架先显示对应编辑页, 再提示是否放弃更改. 默认聚焦"继续编辑". 选择继续编辑时, 编辑页保留输入. 选择"放弃更改"时, 框架返回发起关闭的页面, 成功后才移除草稿.
- 批量关闭时, 框架按标签顺序逐个确认. 取消时停止处理后续标签. 已关闭的标签保持关闭.
- 保存期间尝试关闭时, 框架提示正在保存并保留标签. 请求结束后可以重试.
- 关闭当前编辑页或通过浏览器返回时, 路由守卫检查未保存的内容.

扩展标题解析时继承 `GeexReuseTabService`. 组件的title更新使用Router当前地址确定归属; 缓存页面仅在活动且参数变化或明确forceReload时重新加载.
