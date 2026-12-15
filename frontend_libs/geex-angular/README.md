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
  provideGeexCommon,
  provideGeexDelonBase,
  provideGeexApollo,
  provideGeexI18n,
  provideGeexStartup,
  GeexI18nService,
  GeexStartupService,
  GeexHttpInterceptor,
  GeexTranslateLoader,
  loadEnvironmentOverrides,
  GEEX_APP_PERMISSION,
  GEEX_API_BASE_URL,
  GEEX_AFTER_LOGIN_NAVIGATE,
} from "@geexcode/geex-angular";
import { ALAIN_I18N_TOKEN } from "@delon/theme";

await loadEnvironmentOverrides(environment);

bootstrapApplication(AppComponent, {
  providers: [
    provideGeexCommon(),
    ...provideGeexI18n(hostI18nPacks),
    { provide: ALAIN_I18N_TOKEN, useExisting: GeexI18nService },
    { provide: GEEX_APP_PERMISSION, useValue: AppPermission },
    { provide: GEEX_API_BASE_URL, useValue: environment.api.baseUrl },
    { provide: GEEX_AFTER_LOGIN_NAVIGATE, useValue: () => window.clearHistory() },
    GeexHttpInterceptor,
    { provide: HTTP_INTERCEPTORS, useExisting: GeexHttpInterceptor, multi: true },
    ...provideGeexStartup({ /* getOAuthConfig, defaultMenus, settingKeys, onDebuggerInit */ }),
    provideAppInitializer(() => inject(GeexStartupService).load()),
    ...provideGeexDelonBase({ reuseTab: { /* ... */ } }),
    ...provideGeexApollo({
      baseUrl: environment.api.baseUrl,
      possibleTypes: introspection.possibleTypes,
    }),
  ],
});
```

- `provideGeexCommon()` — headless modules only.
- `provideGeexI18n(packs)` — `GeexI18nService` + `GEEX_I18N` / `GEEX_I18N_PACKS`; host owns zh-CN/en-US dictionary data; also wire `ALAIN_I18N_TOKEN` → `GeexI18nService` and `TranslateLoader` → `GeexTranslateLoader`.
- `provideGeexStartup` / `GeexStartupService` — inject Core service directly (no host facade).
- `provideGeexDelonBase()` — `GeexRouter` + `GeexReuseTabStrategy` + shared tab policy, configured with `reuseTab`.
- `GeexHttpInterceptor` — default zh-CN status messages + `/authentication/login`; override via `GEEX_HTTP_STATUS_MESSAGES` / `GEEX_LOGIN_PATH` / hooks.
- `provideGeexApollo` — default typePolicies + error/silent/WS links + **multipart upload** (`extract-files`); host must pass `baseUrl` + `possibleTypes`. Opt out: `enableUpload: false` or custom `createHttpLinkInstance`.
- `loadEnvironmentOverrides` — merges `/assets/environment.override.js` into host `environment`.

## Apollo cache policy

`provideGeexApollo` defaults `query.fetchPolicy` to `no-cache`: each query reads from the network without writing its result to the Apollo cache. `watchQuery` defaults to `cache-first`. Callers can override either policy per operation.

Mutation operations use `errorPolicy: "none"`. A response containing GraphQL errors rejects the write even when it includes data. Queries and watched queries default to `"ignore"`. Request `"none"` on a query that needs a complete result. See the [BlobStorage contract](../../framework_modules/Geex.Extensions.BlobStorage/README.md) for attachment lookup and reuse.

## Saving and confirming changes in 11.0.0

Use the `mutation` instance on the business component base. Standalone components can create `readonly mutation = new GeexMutation()` in an Angular injection context. Bind the save button to `mutation.pending()`. Only a confirmed result should clear input, navigate or report success.

```ts
const request = { id, ...changedFields(original, editableFields) };
const saved = await this.mutation.run(editUser, { request }, data => data.editUser?.id === id);
if (!saved) return;
await this.back(true);
```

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

In `RoutedEditComponent<Params, Detail, FormValue>`, declare the form input independently of query results. Computed totals can stay in `Detail`. Call `this.bindForm(form)` once after loading or resetting controls. It captures an independent baseline for nested lines and attachments. Normalize both snapshots before calling `changedFields`. Call `back(true)` only after the server confirms success. A failed save keeps the original baseline and the current inputs.

For a routed editor, import `EditPageLayoutComponent` and give the page a localized title for the current action. Project the horizontal form into the card. Use `editActions` for actions such as resetting a setting. Use `[fixedActions]="true"` for long approval forms. The page owns validation, permissions, submission and navigation.

~~~html
<edit-page-layout [title]="title()!" [saving]="saving()" [disabled]="entityForm.invalid"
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
| `GEEX_*` tokens | Host i18n / permission / HTTP / blob / org / exception injection |

Override: subclass `protected` hooks (`handleRouteReload`, `onTableSort`, `filterBatchIds`, `afterClose`, `getNodeKey`, ...). No Page-Token ladder.

### Tenant type

Hosts should use Core `Tenant` from `@geexcode/geex-angular`. For legacy `ITenant` imports, `export type ITenant = Tenant` is available from the package.

### P2 UI (provide-layer)

| Area | Exports |
|------|---------|
| Approve | `ApproveButtonComponent`, `ApproveBadge`, `GEEX_APPROVE_STATUS_OPTIONS` |
| Permissions | `PermissionTransferWidget`, `PermissionsComponent`, `GEEX_PERMISSION_FILTER` |
| Org tree | `OrgTreeSelectWidget`, `OrgTreeSelectPickerDirective`, `GEEX_ORG_OWNERSHIP_FILTER`, `GEEX_SUPER_ADMIN_USER_ID` |
| Upload | `GeexUploadComponent`, `GeexUploadWidget`, `GEEX_BLOB_*` tokens |
| Guards | `CurrentPlatformRedirectGuard`, `GEEX_MOBILE_PATH_SUFFIX` |
| Exception | `Exception403/404/500Component`, `geexExceptionRoutes`, `provideGeexExceptionRoutes()` |
| Header chrome | `HeaderUserComponent` (`GeexAuthLogout` + `GEEX_PROFILE_PATH` / `GEEX_PROFILE_LABEL`), `HeaderI18nComponent`, fullscreen/search/clear-storage |
| i18n | `GeexI18nService`, `LangObject`, `provideGeexI18n`, `GeexTranslateLoader` |

Host must provide blob GraphQL documents via `GEEX_BLOB_CREATE_DOCUMENT`, `GEEX_BLOB_LIST_DOCUMENT`, `GEEX_BLOB_DELETE_DOCUMENT` (from generated `mutations.gql` / `queries.gql`).

## Host-only (not in Core)

- **debugger-blocker** (product policy + `eval`) — keep in app `shared/services`
- i18n **packs** (`zh-CN` / `en-US` with permissions / module-registry merge) — provide via `provideGeexI18n`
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
  { path: "edit/:id", component: EditPage, data: { tab: { reuse: "none" } },
    canDeactivate: [page => page.canLeave()] },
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
private readonly tabs = inject(GeexTabService);

this.tabs.open(["/identity/user/edit", user.id]);
await this.tabs.closeCurrent({ fallbackUrl: "/identity/user", refreshOrigin: true });
```

`open`记录来源完整URL到history.state. `closeCurrent`在守卫允许并成功返回后移除当前标签, `refreshOrigin`使来源页面重新加载. 直接访问没有来源的页面时使用fallbackUrl. `openMenu`的纯路径入口恢复已有标签最新URL, 传入query/fragment时使用指定地址. 普通Router导航及浏览器前进/后退按请求地址执行.

返回固定业务目标的入口可用 `router.navigate(commands, { closeCurrentTab: true, replaceUrl: true, forceReload: true })`. 关闭意图与浏览器历史替换分别配置. 带canDeactivate且未显式设置runGuardsAndResolvers的路由统一使用always, 涵盖query/fragment切换. 主应用使用urlUpdateStrategy: "deferred"和canceledNavigationResolution: "computed", 地址在守卫通过后提交, 浏览器历史由Angular管理.

扩展标题解析时继承 `GeexReuseTabService`. 组件的title更新使用Router当前地址确定归属; 缓存页面仅在活动且参数变化或明确forceReload时重新加载.
