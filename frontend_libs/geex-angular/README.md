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

## Module discovery

Deploy a backend that provides `Query.enabledModules: [String!]!` before updating the admin. The anonymous query returns the distinct, sorted client keys of modules enabled in this host, including transitive dependencies. A Geex module opts in by overriding `ClientModuleName` with its Angular key, for example `protected override string ClientModuleName => "multiTenant";`. Modules without a public key remain private. A key describes module availability. Server authorization and tenant-specific checks still apply.

```graphql
query {
  enabledModules
}
```

`provideGeexStartup` loads this list once per application before resolving a tenant or signing in. An extension can obtain a read-only signal with `inject(GeexModuleActivation).enabled("multiTenant")`. Share it through the extension's public API. In pages, use the extension directly.

```ts
import { geex } from "@geexcode/geex-angular";

if (geex.multiTenant.enabled()) {
  // Show the tenant selector, including when the host is selected.
}
```

Keep `provideGeexMultiTenant()` registered for authentication and identity. With the backend module absent, initialization uses the host and ignores a remembered tenant. The admin hides tenant controls and excludes tenant entries when merging default, stored and contributed menus. Guard every tenant-only route with `multiTenantEnabledCanMatch` from `@geexcode/geex-extensions-multi-tenant` alongside the existing permission checks. A direct link to a disabled route goes to `/exception/404`. If discovery fails, retry startup before continuing. Reload the admin after the server's module configuration changes.

## Starting an OAuth login in v11

Register `provideGeexAuthentication()` and inject `GeexAuthLogin` from `@geexcode/geex-angular`. Replace calls to `storage.loginParameters(...)` and `oauth.initCodeFlow(...)` in custom login pages with a single call after authentication succeeds.

```ts
private readonly login = inject(GeexAuthLogin);

signIn(returnUrl: string, token: string, remember: boolean): void {
  this.login.start(returnUrl, { token, remember });
}
```

Pass `{ token }` for a new registration. WeChat uses `establishSession({ token, returnUrl })` and delegates to the same entry. A new login defaults to persistent storage, including after an abandoned tab-only attempt. An automatic challenge for an existing valid session keeps that session’s storage scope. Pass `remember: false` to keep PKCE state and credentials in this tab and request `geex_tab_only=1` from the issuer. The `oauthStorage` option still supplies the persistent store. The storage adapter now lives in `@geexcode/geex-angular`.

### Signing out

Call `GeexAuthLogout.logout()` to cancel the current session. After a successful server-side revocation of that session, call `finishLogout()` directly. Both paths clear the local user and permissions. When the OIDC client has a `logoutUrl`, the issuer handles the return to the registered login page. Without an end-session endpoint, the Angular router opens `GEEX_LOGIN_PATH` and invokes `GEEX_AFTER_LOGIN_NAVIGATE`.

### Recovering a tenant link

Startup resolves an explicit `__tenant` before activating an existing session, with or without `_autoLogin=1`. Even a code matching the cookie is checked. A successful auto-login retains the business parameters and fragment.

When startup initiates an automatic challenge, the default authorization module calls `GeexStartupService.consumeAutoLoginRedirect()` before checking the current session. It cancels only the first guarded navigation in the departing document, including for an already signed-in user. On return, a valid tab-only session can resume the original business link even if the issuer has no shared session. Subsequent navigations apply the normal tenant checks for a valid session or redirect anonymous users to the configured login path with the business URL.

During startup, modules can read `GeexStartupService.pendingAutoLoginRedirect` without consuming the guard decision. A module must finish its initial data load before this promise can settle. Schedule live subscriptions separately. When the promise resolves to `true`, leave them for the document that handles the return. When it resolves to `false`, subscribe only if the session is still current. Outside startup the getter returns `null`. The messaging module follows this pattern for the unread inbox.

A tab keeps its own tenant selection. Geex adds `__tenant` to requests and to the WebSocket handshake on each connection. Host requests carry an empty value in the query so a proxy can drop the empty header without falling back to the tenant cookie from another tab. Preserve blank query values when forwarding these requests.

In a multi-tenant admin, place this route first in the root `Routes` array. Import `inject` from `@angular/core` and `GeexStartupService` from `@geexcode/geex-angular`. Adjust the import path to the installed authentication module.

```ts
{
  path: "**",
  canMatch: [() => !!inject(GeexStartupService).tenantRecovery],
  loadComponent: () => import("./modules/authentication/pages/tenant-recovery.page")
    .then(m => m.TenantRecoveryPage),
}
```

A failed target opens `TenantRecoveryPage` at the login URL. A nonempty `__tenant` on a host without the module shows the generic not-found message with retry and home actions. This prevents the original operation from resuming under the wrong identity. With the module enabled, only UI and tenant modules initialize during recovery. Use `tenantRecovery.issue` to distinguish `invalid`, `disabled` and `unavailable`. Display the target code and saved selection as text. Reloading or cancelling the switch preserves this history entry. `tenantRecovery.retry()` reopens the original link. Call `tenantRecovery?.finish()` just before reloading after an explicit `switchTenant` result of `"applied"`.

Upgrade Angular, authorization, authentication and multi-tenant together. Move the root match from the inline `TenantSelectionComponent` to the recovery page and install the new translations. The page owns failure feedback. Use `SilentApollo` for tenant checks handled by the page. A silent HTTP request now leaves 401 feedback to the caller too. Use the default client for the standard session-expired prompt. Keep the selector in login and registration forms. For a custom authorization module using `LocalStorageACLService`, await `restore()` during module initialization.

### Exception pages

Mount the public routes outside the authenticated layout, before the final wildcard. Replace local 403/404/500 wrappers with the exported children.

```ts
import { geexExceptionRoutes } from "@geexcode/geex-angular";

const exceptionRoute = { path: "exception", children: geexExceptionRoutes };
```

- The 403 page offers account switching. Signed-in users can also open their profile. Override `GEEX_EXCEPTION_403_PROFILE_PATH` (default `/identity/me`) and optionally `GEEX_EXCEPTION_403_PROFILE_LABEL` on this route.
- The 404 page returns home. The 500 page starts a fresh application load. It offers retry when `GeexStartupService.startupRetryUrl` identifies a same-origin business page from the failed startup. Opening the 500 URL directly offers home only.
- For domain errors, import `GeexExceptionPageComponent`. Choose an illustration (`403`, `404` or `500`), pass localized text, and supply the applicable actions. The illustration has no effect on routing or HTTP status. The optional `context` slot accepts details such as the tenant code.

```html
<geex-exception-page illustration="404" [heading]="labels.heading" [description]="labels.help">
  <div context>{{ recordName }}</div>
  <button nz-button nzType="primary" (click)="retry()">{{ I18N.Geex.exception.retry }}</button>
</geex-exception-page>
```

## I18N

宿主在启动时注册一次 `provideGeexI18n(i18nPacks)`. 模块在 `i18n/zh-CN.ts` 和 `i18n/en-US.ts` 中提供同名词条, 由 `module-registry.ts` 汇入宿主的 `"zh-cn"` 和 `"en-us"` 语言包. 宿主通过声明合并扩展 `GeexI18n`, 让编辑器能检查词条路径. `GeexI18nService.use(lang)` 负责切换语言.

页面和提示统一从 `I18N` 读取文案. 继承 `BusinessComponentBase` 的页面使用 `this.I18N`, 模板直接使用 `I18N`. 独立组件和服务使用 `readonly I18N = inject(GEEX_I18N)`. 在 Angular 注入上下文之外, 从 `@geexcode/geex-angular` 导入 `I18N`.

| 场景 | 写法 |
| --- | --- |
| 固定键 | `this.I18N.Common.list.refresh` |
| 运行时才确定的键 | `this.I18N.permissions.get(permissionName)` |
| 带参数的完整句子 | `this.I18N.Geex.editDraft.unsavedTitle.replaceAll("{page}", () => page)` |
| 模块自定义确认标题 | `protected override get unsavedConfirmTitle() { return this.I18N.ApprovalFlows.unsavedLeaveConfirm; }` |

保存字典根引用, 在显示提示时再读取词条. 这样缓存的标签页也能在下一次操作时使用新语言. 文案的语序由各语言包中的完整句子决定. 业务代码应避免按 locale 分支选择文案, 也应避免直接使用 `TranslateService` / `translate` 管道 / `fanyi()` 取词.

列定义等派生数据用 `computed(() => [{ title: this.I18N.Common.list.refresh }])` 读取当前词条. 需要简写模块前缀时使用 getter, 例如 `get labels() { return this.I18N.ApprovalFlows; }`. 这样语言切换和运行时合并词条都会使派生数据重新计算. 菜单配置的 `i18n` 填词条路径, `text` 是菜单数据要求的默认值. 枚举值/权限码和 GraphQL 变量保留原始值, 在渲染时翻译对应标签.

业务词典可直接声明 `get` 词条. 例如字段 `Get` 的列标题读取 `this.labels.fields.get`. 仅在该层没有 `get` 词条时, 框架才提供 `dict.get(key, fallback)` 查询方法. 若同层已经声明 `get`, 动态读取请使用 `dict[key] ?? fallback`.

编辑页使用 Delon SF 时, 将字段结构和当前译文分开. 在组件中导入 `GeexFieldTextDirective`, 在 `<sf>` 上绑定 `[geexFieldText]="fieldText()"`. 例如 `readonly fieldText = computed(() => ({ name: { title: this.I18N.Settings.columnName } }))`. 每个键对应顶层字段, `title` 为标签, 可选 `placeholder` 和 `description` 为纯文本. 当语言变化时, 指令应在原控件更新文案. Delon 的 locale 负责校验提示. 通过独立的 `schema` 和 `formData` 输入切换业务记录. 自定义控件用 `GEEX_I18N` 读取当前词条, 表单局部的 Alain 语言事件由指令接管.

升级宿主时, 在应用和需要框架提示的独立测试中注册 `provideGeexI18n(packs)`. 个人中心入口的 `GEEX_PROFILE_LABEL` 和 `GEEX_EXCEPTION_403_PROFILE_LABEL` 仅用于显式覆盖, 使用 `inject(token, { optional: true }) ?? this.I18N.Common.menu.profile` 读取. `GEEX_HTTP_STATUS_MESSAGES` 仅提供宿主显式覆盖的状态码, 其余状态码由拦截器读取 `I18N.Geex.http.status`.

`ListPageLayoutComponent` 通过 `I18N.Geex.pagination` 显示分页范围和总数. 直接使用 Delon `st` 时, 通过 `[page]="{ total: I18N.Geex.pagination }"` 绑定当前词条. 分页文案保留 Delon 规定的 `{{range[0]}}` / `{{range[1]}}` / `{{total}}` 占位符.

[批量操作](#batch-operations-in-v11)的确认标题接收纯文本. 插入记录名时使用 `labels.confirmDelete.replace("{name}", () => item.name)`, 由组件统一转义标题中的特殊字符.

框架随包提供 `Geex` 下的中英文默认值, 包括草稿/会话/批量操作和 HTTP 提示. 宿主可在对应语言包中仅覆盖所需的键. 例如下列配置只改中文保存提示, 其余词条继续使用默认值.

```ts
provideGeexI18n({
  "zh-cn": { ...zhCN, Geex: { editDraft: { saving: "正在同步, 请稍候." } } },
  "en-us": enUS,
})
```

单独测试编辑页的离开确认时, 将 `provideGeexI18n(i18nPacks)` 加入 TestBed 的 providers. 验证文案前, 通过 `TestBed.inject(GeexI18nService).use("en-us")` 选定语言.

## Apollo cache policy

`provideGeexApollo` defaults `query.fetchPolicy` to `no-cache`: each query reads from the network without writing its result to the Apollo cache. `watchQuery` defaults to `cache-first`. Callers can override either policy per operation.

Mutation operations use `errorPolicy: "none"`. A response containing GraphQL errors rejects the write even when it includes data. Queries and watched queries default to `"ignore"`. Set `errorPolicy: "none"` explicitly on queries that establish an editable form baseline. Only a successful lookup with no matching record can close the editor as missing. Propagate query errors to the route error handler so reopening the same URL retries the request. Bind the form only after the response matches the active route. See the [BlobStorage contract](https://github.com/geex-framework/geex/blob/main/framework_modules/Geex.Extensions.BlobStorage/README.md) for attachment lookup and reuse.

## Array queries in 11.0.0

`firstOrDefault`, `lastOrDefault` and `singleOrDefault` return `undefined` for an empty result unless you supply a default. This applies to mutable and readonly arrays. A single function argument is a predicate. To return a function as the default, pass it as the second argument. Multiple matches still cause `singleOrDefault` to throw.

```ts
const selected = organizations.firstOrDefault(org => org.code === code);
const firstKey = keys.firstOrDefault("none");
const sorted = rows.orderBy(row => row.region).thenByDescending(row => row.amount);
```

Each sort returns a new array. Assign the returned value to preserve the order. Start a new sort with `orderBy` to reset the earlier rules. The declaration for `toDictionary` has been removed because the extension had no implementation.

## Saving and confirming changes in 11.0.0

Use Angular's `form.dirty` to decide whether leaving needs confirmation. If a user changes A to B and then back to A, the form stays dirty. The update payload can still be empty. Bind custom inputs such as a permission tree through `ControlValueAccessor`. When a user action changes controls programmatically, call `markAsDirty()` on the affected control. Loading, filtering and displaying options should leave the form pristine.

`this.fb.build()` returns a `GeexTypedFormGroup`. Its `getChanges()` compares editable values against a deep copy of their initial values. Supply a projection to select fields and apply the same API conversion to both values.

```ts
type FormValue = { name: string; description: string };
const editable = (value: FormValue) => ({
  name: value.name.trim(),
  description: value.description || null,
});

// Inside a RoutedEditComponent
readonly save = async (form: GeexTypedFormGroup<FormValue>): Promise<boolean> => {
  const id = this.entity!.id;
  const changes = form.getChanges(editable);
  if (!Object.keys(changes).length) {
    this.msgSrv.info(this.I18N.Geex.editDraft.noChanges);
    return false;
  }
  const request = { id, ...changes };
  return !!await this.mutation.run(editItem, { request }, data => data.editItem?.id === id);
};
```

Omitted or `undefined` fields stay unchanged. Use `null` for a clearable scalar, `[]` for an empty collection and literal `false` or `0` to set those values. Use `changedFields(original, current)` for two plain objects outside a form.

For partial updates, check the normalized changes after filtering out fields the user cannot edit and before adding `id` or `revision`. If the result is empty, the editor should show `I18N.Geex.editDraft.noChanges` once and stop before any permission preview, version lookup or mutation. Return `false` from a routed save or an `openForm` submit callback. In a `configureForm` callback, return without calling `success()`. The editor stays open with its input, baseline and dirty state intact. Creation and actions that submit a complete form follow their own contracts.

In V11, bind the editable fields with `[form]`, pass the save function through `[saveAction]` and handle navigation in `(saved)`. Use the same boolean result for creation and editing. Save the ID from a confirmed creation before returning `true`. If navigation is cancelled, a subsequent save requires edit access and targets the same record.

For a GraphQL mutation, pass the document, variables and a receipt check. For an SDK call, pass a callback and a receipt check. When upgrading, remove the trailing draft options from both forms. Forward the callback context directly to the SDK. The upload SDK sets multipart mode.

```ts
const result = await this.mutation.run(createItem, { request }, data => !!data.createItem?.id);

const uploaded = await this.mutation.run(
  context => geex.blobStorage.create({ request: { file, storageType } }, context),
  data => !!data.createBlobObject?.id,
);
```

The framework recognizes a standard creation by the single root field `createX(request: $request)`, even if the field is aliased. An SDK method that issues an ordinary create uses `context?.forCreate()` as its Apollo context. Business fields such as `requestNo` have no effect on this choice.

When upgrading payment, refund or approval operations that already reconcile a lost receipt, import `RECONCILED_CREATE` from `@geexcode/geex-angular`. Pass it as the fourth argument to `mutation.run(document, variables, confirmed, RECONCILED_CREATE)` or as `context: RECONCILED_CREATE` in the SDK's Apollo call. This leaves replay handling and receipt checks to that operation. Keep the three-argument call for ordinary forms.

The approval wizard uses this context for standalone applications with a request number and for applications linked to a record with a revision. A link to an unversioned record keeps the default receipt check.

For `GeexEditConflict.reject`, provide `review` to compare a fresh read with the draft. You can remove a redundant `confirm` callback in this case. If the operation requires confirmation before refreshing, provide `confirm` alone.

For each ordinary create, the Geex Apollo link sets `X-Geex-Create-Attempt` automatically. Deploy the server update to all instances first. Allow this header in custom CORS policies and forward it unchanged through proxies, including for multipart uploads. Servers sharing the same Redis database and application namespace reserve each attempt for 20 minutes. If a connection drops after a write and the browser resends the request, a repeated attempt returns the GraphQL error `CreateResultUnconfirmed`. This tells the editor to ask the operator to verify the original result. Older clients that omit the header have no transport replay protection.

A new editor route, replacement form or newly opened dialog starts an independent draft. Editing values keeps the current draft. If the creation receipt is missing, check the list in another tab or ask a colleague with list access. The next save asks you to verify the result. Confirming that the record was not created enables a separate submission.

The layout checks validity and locks input, extra actions, Save, Cancel and Back until the promise settles. A `false` result or exception keeps the values and baseline for retry. A `true` result makes the same form pristine, updates its baseline and emits `saved` after unlocking. A replaced or destroyed form ignores the late completion. Use the optional `[busy]="mutation.pending"` signal only for an independent action such as an approval. The layout reads it synchronously when a route guard runs.

When a module provides an operation that handles conflicts and owns its local state, pass it the page mutation. For example, the inbox calls `run` and tracks rejected read receipts across pages. Use a callback so duplicate clicks cannot start another request. A rejected request or an unconfirmed result returns `undefined`. Check for `undefined` explicitly when `false` or `0` can be a valid result.

```ts
const receipts = selectedMessages.map(({ receipt }) => receipt);
if (!await geex.messaging.acknowledge(this.mutation, receipts, userId, () => this.selection.clear())) return;
await this.refresh();
```

After `await mutation.run(...)`, check `mutation.conflicted` for an HTTP 409 or GraphQL `Conflict`. Use `isGeexConflict(error)` for a preview query that rejects stale selections. The shared adapter reads the GraphQL extensions from a direct error, an Angular HTTP response or the [Apollo ServerError response body](https://www.apollographql.com/docs/react/api/errors/ServerError). When the response lacks those extensions, pages receive a conflict without a field or reason.

On a routed edit page, capture the saved detail with `this.rememberSaved(detail)` after the operation succeeds. The response can precede the transaction commit. Call `revisionForEdit` only for a nonempty edit. The first edit uses the reviewed revision. After a save, the method compares a fresh detail with the saved result before adopting its committed revision.

```ts
const revision = await this.revisionForEdit(item, readById,
  latest => this.rejectEdit(item, readById, applyDetail, latest));
if (revision === undefined) return false;
```

When the comparison detects a change, pass the supplied detail to the first review. On a versioned page with `editReview`, handle a failed edit with `if (!result) return this.reviewEditFailure(form);` after any field-specific validation. The helper reads the original target on conflict or when `mutation.notFound` reports a single business `NotFound` error. A missing dependency can cause the same error. If the target still has its original version, the draft stays editable. If the target is missing or the read fails, keep the draft and its edit address. At the start of save, use `if (this.editConflict.has(form)) return this.editConflict.retry(form);` so the next attempt only reads the target.

`RoutedEditComponent` tracks replacement of `entityForm` with an Angular signal. Use the inherited accessor and pass a newly built form to `this.bindForm(form)` when applying a fresh detail. A zoneless view then shows the new fields even when the title and route are unchanged. Remove any field declaration in the derived class that shadows `entityForm`.

For `mutation.conflict?.reason === "DuplicateValue"`, show the error on the indicated editable field and let the operator correct it. For versioned editors, declare `changeTypes` and an `editReview` adapter with `read`, `apply`, `labels`, `allow` and `project`. When migrating an existing adapter, pass the same pure function to `project` and `form.getChanges`. It maps form values to writable fields and normalizes both the baseline and draft before comparison. For example, trim a name in that function if saving also trims it. Use a complete detail query with `fetchPolicy: "no-cache"` and `errorPolicy: "none"`. The messaging module forwards `onDataChange` events to `GeexDataChanges`. A notification prompts a scoped read. The base class compares the returned revision before opening the same review dialog used after a rejected save. Register component dialogs with `watchChanges` and template dialogs with the `watch` option of `openForm`. If another modal covers the editor, pending changes are checked together when that modal closes. Check `current()` after awaiting the read before changing the displayed record.

When a draft has become stale, `reviewChanges` displays original, latest and edited values in one dialog. Closing or keeping preserves the draft without authorizing a write. Refresh replaces the baseline. An explicit overwrite choice restores only the edited fields on the compared version. The next manual save still requires that version. For grants, deletions, payments or other actions that require a new decision, disable overwrite. For a changed selection, pass `I18N.Geex.mutation.selectionChanged` to the same dialog and ask the operator to select the records again. A timeout leaves the outcome unknown. Check the original operation before issuing another request.

With `ModalComponentBase.watchChanges` and `configureForm`, the native save button and Enter key wait for the active change check to finish. Route form submissions through `nzModalRef.triggerOk()`.

Use `mutation.openForm({ nzTitle, nzContent, form, submit })` for a reactive template form. The shared dialog checks validity, marks invalid fields touched, protects unsaved input and uses the same compact native modal as `ModalComponentBase.formOptions`. Both forms keep focus in a field selected during the opening animation. Discard and refresh prompts initially focus the option that keeps your draft. Only an explicit discard allows the form to close after the prompt has finished closing. The async `submit` callback calls `mutation.run`. Set `nzOkText` for a specific action. Resolve to `true` to close the dialog or `false` to keep the input and release the submit button for retry.

Override `afterClose(result)` for cleanup after a component dialog closes through `success()`, `close()`, native cancel, the close icon, navigation or an external reference. The callback waits for the native close event, including the closing animation. If a discard prompt keeps the form open, cleanup waits too. Keep validation and cancellation guards in `configureForm`.

While `submit` is running, the dialog locks input and ignores cancellation and repeated submissions. Await the refresh in the callback if the original selection must remain fixed until refresh finishes. A component dialog gets the same protection from `configureForm`. Route any form submission through `nzModalRef.triggerOk()` to use its validation and save handler. For a custom multi-step dialog, bind the editable content's `inert` property and guard all close actions with the same pending state.

Pass `afterSuccess` to `mutation.openForm` for actions that need the dialog to have closed, such as refreshing a routed list or navigating to a different tab. The callback runs once after a successful submit and close. For a custom wizard, set `nzCloseOnNavigation: false` and use `registerModalForm(dialog, { dirty, saving, confirm })` with the same cancel callback in `nzOnCancel`. Include earlier steps in the dirty check. Use `confirmDiscard` for the discard prompt.

### Batch operations in V11

| Previous usage | V11 migration |
| --- | --- |
| Override `filterBatchIds` | Validate the target rows in the module's action before opening the confirmation dialog. The module owns rules such as approval state and protected roles. |
| Call `batchOperation("delete", "Role")` | Pass the reviewed rows and the versioned delete operation to `reviewedOperation`. |
| Supply a remark or other business input | Define the typed operation in the module and submit it through `this.mutation.run` after business validation and confirmation. |

Both the list's `batchOperation(document, confirmed, { title, rows })` and the standalone `this.mutation.confirmBatch(rows, document, confirmed, title)` send only `{ ids }`. They reject an empty selection or a missing ID and deduplicate IDs before submitting. The list adds the selection count and scope when `rows` is omitted. Pass `[item]` for a single row.

A command that affects unselected descendants needs a business-specific confirmation. For example, the organization list in `src/app/modules/identity/pages/org/list.page.ts` previews `orgDeletionScope(ids)` and shows the total including descendants. Its `mutation.run` sends both `ids` and `expectedIds` so the server can reject a changed scope.

In a routed role list, use the same action for the row button and the selection toolbar. If the selection includes a built-in role, the action should explain why the whole selection is blocked.

```ts
batchDelete(item?: RoleRow): Promise<boolean> {
  const labels = this.I18N.Identity.role;
  const rows = item ? [item] : this.selectedData();
  if (rows.some(role => role.isStatic)) {
    this.msgSrv.warning(labels.staticDelete);
    return Promise.resolve(false);
  }
  return this.reviewedOperation(rows, async targets =>
    !!await this.mutation.run(deleteRole, { targets }, data => data.deleteRole === true), {
    title: item ? labels.confirmDelete.replace("{name}", () => item.name) : labels.confirmBatchDelete,
  });
}
```

For a command based on displayed data, call `this.reviewedOperation(rows, write, { title })`. Pass the action title alone. Remove any manual `selection.summary(...)` suffix when migrating. The list captures distinct `{ id, revision }` targets before confirmation and adds the count and page scope for the selection. A single visible row action keeps its own title. In `write(targets)`, submit the targets through `this.mutation.run` and return a confirmed boolean.

A cross-page membership lookup preserves the version that belongs to the displayed values. If selecting all pages detects a changed record, paging and sorting keep the rejected version blocked. Accepting the refresh clears the selection so the operator can review the latest records. In a custom row action, call `this.rejectPage(page)` for a conflict and retry the read while `this.pageConflict.has(page)` is true.

For ID-only mutations that report an affected count, compare it with the number of unique IDs. A cancelled dialog or an unconfirmed result preserves the selection. On confirmation, `batchOperation` clears the selection, shows success and refreshes the list. Standalone callers handle their own success feedback and refresh.

## Routed lists and editors in 11.0.0

Include `id` and `revision` in the list fragment for versioned rows. When paging, sorting or refreshing reveals a newer revision, the routed list keeps the original selection and asks the operator to review it. Checking another row leaves the rejected version in place. A confirmed refresh clears the selection so the operator can select fresh rows. When expanding the selection across pages, the list also compares the server fields of unversioned rows such as tenants. Local checkbox state stays outside that comparison.

Implement `protected override async loadPage(params: Params)` on a routed list. Return the typed offset page with `items` and `totalCount`. The base `onRouted` installs the latest result. Move the query from an existing `onRouted` override to `loadPage` and call `await super.onRouted(params)` if the override also sets page state. Each query must use its argument for filters, sorting and pagination. `params()` is the applied route snapshot. `paramsForm` holds the filter draft. Call `search()` to submit the draft from page 1. Reset restores filter defaults and keeps the page size. Pagination, sorting, refresh and post-action reloads use the applied filters and keep the draft in the form. Sorting and page-size changes start on page 1. A direct link with different filters replaces the draft. To switch list modes, call `navigateWithParams({ ...this.params(), ...changes })` with the intended changes. Migrate any code that used `paramsForm.patchValue(...)` followed by `refresh()` to the appropriate action. If that page no longer exists, the active list navigates to the last available page. A background list retries when its tab becomes active. When an action finishes on a detached page, `refresh()` marks the page for a reload on reattachment and resolves to `false` without navigation. If route decoding or a query fails, the list clears rows, total count and selection. Correct an invalid link before retrying. When overriding `onRouteLoadFailed()`, call `super.onRouteLoadFailed()` to keep this behavior. A full result reconciles the selection against the remaining record IDs.

Set `errorPolicy: "none"` on the page query. Use `return requireListPage(data.orders)` in a shared SDK to validate the response even for callers outside a routed list. The list and its cross-page selector expect an array and a nonnegative integer count. A successful empty result has `items: []` and `totalCount: 0`. On a failed query the list keeps the requested page so the user can retry.

For text filters, set a string default in `routeParamsMappings`, for example `username: { position: "queryParams", default: "" }`. For nullable text, use `orgTenant: { position: "queryParams", default: null, type: "string" }`. Omitting the key keeps `null`, while an explicit empty value selects the host. Direct links such as `?username=robot%20demo` preserve spaces and numeric text keeps its leading zeroes. GeexRouter quotes and escapes strings when needed. A value enclosed in double quotes is read as an encoded string. Other parameter types keep their Rison encoding, including dates, booleans, arrays and ordered sort keys.

For V11 lists, replace `params().sort?.name` with `this.sortDirection("name")` for the ST header. The route preserves the user's ordered list of single-key objects. Changing a direction moves that key to the end. Clearing every key restores the list default. Legacy object links retain only the order stored in the URL.

For offset queries whose sort input exposes a unique `id`, send `sort: this.pageSort(params.sort, [{ createdOn: "descend" }])` from `loadPage`. Use the same order for off-page selection and export. The second argument is the optional default when the user has not selected a sort. The helper appends `{ id: "descend" }` to break ties unless the order already includes `id`. It leaves the URL and header state unchanged. Concurrent edits can still change the result set.

For a date-only range, use `this.dateRangeFilter(params.createDate)` on a non-empty range. It includes the start of the first local day (`gte`) and stops before the start of the day after the last one (`lt`). Use the original instants for filters that let the user pick a time.

In `RoutedEditComponent<Params, Detail, FormValue>`, declare the form input independently of query results. Computed totals can stay in `Detail`. Call `this.bindForm(form)` once after loading or resetting controls. It captures an independent baseline for nested lines and attachments. Use `form.getChanges(editable)` to normalize both values before comparison. Native Angular groups also work with the layout when the operation submits all fields.

If the editor stays open after saving, pass the returned detail to `this.rememberSaved(detail)`. A notification can arrive after the user has started another edit. In a custom `checkDataChange`, first verify that the same form and record are still active. If `this.acceptCommitted(latest)` returns true, keep the new draft. The committed detail matches the saved content and supplies the revision for the next edit. For a different server change, start the conflict review before loading related data.

For a routed editor, import `EditPageLayoutComponent` and `EditLoadErrorComponent`. Set `title` to the localized action. With `recordName`, the breadcrumb shows the action before the saved name. The name is the final heading and the workspace tab title, for example `Identity > Roles > Edit role > user`. Without a record name, the action is the heading. Supply `recordUrl` when the record has a detail route. Reserve status tags for business state. Project the horizontal form into the card. The page owns business validation, permissions and the operation contract. The layout runs the save action. `RoutedEditComponent.onSaved()` refreshes the originating list and closes the source editor. For a separate confirmed action that keeps the editor open, call `this.invalidateOrigin()` to notify that same list. Discard any invalidated form before reloading and let the user retry the read independently.

When a list route requires a query permission, declare it on the editor, for example `protected override readonly listPermission = AppPermission.inventory_query_product;`. Use the same permission for the list route guard. A saved tab origin takes precedence. Without an origin, the default `fallbackUrl` returns to the relative list route when the permission is granted or omitted. If the user lacks the declared permission, the editor returns to `/`. Override `fallbackUrl` for a different destination if your host restricts its home page.

The editor keeps Save and Cancel together at the bottom right of the viewport. Cancel and the header Back button both emit `back`. Connect this event to the same close handler and protect unsaved edits with `canLeaveGeexEdit`. Invalid and pending forms cannot submit. Use `disabled` for additional business rules that still allow cancellation. Project additional actions through `editActions`. They remain available independently of the Save and Cancel pair when `showSave` is false.

In v11, routed entity editors use the fixed footer by default. Remove explicit `fixedActions` bindings from those pages. A standalone configuration form without a return route can set `[showBack]="false" [fixedActions]="false"` to keep its action inside the card.

When a detail query fails or returns incomplete data, let `onRouted` throw. The route reports the failure and exposes `routeLoadFailed()`. Retry reloads the same URL once, even after repeated clicks. Close the editor only if a successful read confirms that the record is absent. A failed read after a write needs its own recovery so the editor can retain the draft and its original revision.

~~~html
@if (routeLoadFailed()) {
  <geex-edit-load-error (retry)="retryRouteLoad()" (back)="close()" />
} @else if (entityForm && !loading()) {
  <edit-page-layout #editor [title]="entity ? labels.editTitle : labels.createTitle" [recordName]="entity?.name"
                    [form]="entityForm" [saveAction]="save" [showSave]="canSave()"
                    (back)="close()" (saved)="onSaved()">
    <form nz-form nzLayout="horizontal" [formGroup]="entityForm" (ngSubmit)="editor.submit()">
      <nz-form-item>
        <nz-form-label nzRequired>Name</nz-form-label>
        <nz-form-control><input nz-input formControlName="name" /></nz-form-control>
      </nz-form-item>
    </form>
  </edit-page-layout>
}
~~~

### Standard pages in v11

Import the shared compact theme once from the admin application's global Less file. It includes the Delon system, ABC, default and blank layouts, and the NG-ZORRO compact theme. Import optional NG-ZORRO component styles such as `ng-zorro-antd/code-editor/style/entry.less` before the shared theme so their defaults cannot reset the palette or compact sizing. Keep brand assets in the application.

~~~less
@import '@geexcode/geex-angular/styles/admin.less';
~~~

For a white logo on a transparent background, add `.geex-white-wordmark(url('./assets/logo-full.png'), 33%);` after the import. Supply the host's image and the horizontal position where the icon ends. Skip the mixin for artwork already designed for a white header.

When upgrading an existing host, replace the previous Delon theme imports and local copies of the navigation, table, form and modal rules with this entry. Keep `reuse-tab[geexTabs]` and `.content-main` as siblings inside `.content-wrapper`. The theme reserves the sticky navigation height and sets the page edges and panel gaps together. Headers use the card content inset. A detail sidebar follows the measured header height when filters or metadata wrap.

The list, detail and edit layouts share `GeexPageHeaderComponent`. Ancestors come from the current menu. Pass `parentUrl` for a detail or edit route whose parent menu cannot be inferred. Place status in `#headerTags`, page commands in `#headerAction`, and short metadata in `#headerInfo`. For a top-level configuration page use `[showBack]="false"`. Place a secondary table in `[listExtra]` within the list body. The return button sits at the right end of the heading. Use `#headerTab` only when switching views of this page. Bind a small native `nz-tabs` to the same state as the content and keep secondary actions with that content.

~~~html
<list-page-layout [title]="labels.title" [data]="data()" [columns]="columns()" [total]="total()"
    [pi]="params().pi" [ps]="params().ps" [loading]="loading()" [selection]="selection"
    (refresh)="refresh()" (tableChange)="tableChange($event)">
  <ng-template #headerAction><button nz-button nzType="primary" (click)="create()">{{ labels.create }}</button></ng-template>
  <form filters nz-form nzLayout="inline" [formGroup]="paramsForm" (ngSubmit)="search()">
    <geex-filter-bar [summary]="appliedSummary()" (resetFilters)="reset()">
      <input nz-input formControlName="name" />
      <ng-template #extendedFilters><input nz-input formControlName="code" /></ng-template>
    </geex-filter-bar>
  </form>
  <button selectedActions nz-button [disabled]="!selectedData().length" (click)="archive()">{{ labels.archive }}</button>
</list-page-layout>
~~~

Use `GeexFilterBarComponent` inside the filter form. Use a select for status. Supply `summary` with one string per active extended filter from the applied parameters. The collapsed control shows the count and a tooltip. A custom `filterActions` slot replaces the default query and reset buttons.

Bind `[selection]="selection"` and `(tableChange)="tableChange($event)"` to the same page. The layout reconciles the visible rows before forwarding a checkbox event. An override can update its actions from the complete selection, including rows on other pages. When using a bare ST, the base hook reconciles the current page itself.

Replace `[selectedCount]` with `[selection]="selection"`. The layout adds a checkbox column when needed. The ST header toggles the current page. Select all loads every matching page into one selection keyed by record ID. A change of query scope clears the selection. Paging, sorting and refreshing recheck off-page selections even if the total count is unchanged. The toolbar shows how many selected records stopped matching until the next query or selection change. New matches stay unchecked. Use `selectedData()` for business actions. During verification it returns an empty array. A failed check clears the unverified selection. When an endpoint supports ID filtering, implement `loadSelectedPage(params, ids)` with the same query and an additional `id: { in: ids }` condition. Each call gets page 1 sized for the ID batch. Otherwise the base class loads the other pages. For custom server lists call `selection.apply(filters)` before loading, then `await selection.refreshPage(rows, totalCount, pageIndex, pageSize)` and display the returned removal count. Page indexes start at 1. The synchronous `show(rows)` method only identifies the visible rows. Bind business commands to `selectedActions` and whole-table commands to `tableActions`. The built-in export captures the selected rows and visible business columns when clicked, then writes them to XLSX in table order. The built-in `enum`, `tag` and `badge` types export their displayed labels. Use `exportValue` for custom cells or to export a code. Set `exported: false` to exclude a column. For a complete local array use `new GeexListSelection<Row>()` and `[page]="{ front: true }"`. Call `selection.reconcile(rows)` after replacing the array to refresh selected values and remove vanished records while preserving the current page.

The list layout displays ordinary text and untyped `format` results literally. For columns that intentionally render markup, set `safeType: "html"` or use an Angular template. Explicit `safeType`, custom renderers and typed columns keep their configured behavior.

Column headings follow the alignment of their values. Set alignment once on the column. The info alert keeps the selection summary, batch actions and table commands together and highlights the selection when records are checked.

| Content | Heading and cell alignment | Column configuration |
| --- | --- | --- |
| IDs, names, codes, order references, messages and descriptions | Left | Leave the text column at its default, even if a particular value is short or contains only digits. |
| Selection controls, status indicators and actions | Center | The layout centers `checkbox`, `radio`, `yn`, `badge`, `tag`, `enum` and `buttons` unless the column sets `className`. |
| Dates, Cron expressions and other short values | Center | Use ST's `date` for dates and `className: "text-center"` for short text. |
| Amounts, counts and sizes | Right | Use ST's `number` or `currency`, or `className: "text-right"` to keep custom formatting. |

Omit `width` on ordinary columns. For example, `{ title: labels.name, index: "name", fixed: "left" }` pins the name and the leading checkbox. Use `fixed: "right"` on frequently used actions at the end of a wide table. The compact theme casts a shadow onto the scrolling columns only where a pinned edge covers content. On narrow cards the action column scrolls first, then the identifier. The built-in ST keeps values on one line and shows full text on hover.

For flat lists, the layout measures the widest header or visible cell in each automatic column after ST applies permissions, formatting and paging. Front pagination, new rows, column changes and resizing the list or viewport update the measurement. Only the buttons shown on the current page contribute to the action width. Ordinary text is capped at 280px, with room for a wider header. Set `width` explicitly to reserve space for a composite cell or a longer preview. Explicit widths take precedence. The layout writes measurements through ST's `widthConfig`. A resize keeps the column definitions stable so row formatters and action predicates run only for data or column changes.

Before rendering and without a DOM, the layout reserves space by column kind without reading row values or calling business callbacks. An empty table keeps at least 224px for `index: "id"`, 168px for dates, 144px for numeric values and 180px for ordinary text.

For a flat list of pixel widths the layout adds them to set the horizontal scroll width. An explicit `scroll.x` takes precedence. Set it yourself for grouped or percentage columns. Use a title or tooltip for long content in a custom template. Keep the original value available for export.

Standalone ST tables use the host theme for headers. Set the alignment of custom cells on their columns.

Place connection warnings in `[listNotice]` and a short summary in `[tableSummary]`. A projected `st` can supply custom row templates. Give the layout a `#layout` reference and bind `[data]="layout.tableRows()"`, `[columns]="layout.tableColumns()"`, `[widthConfig]="layout.tableWidths()"`, `[scroll]="layout.tableScroll()"`, `[responsive]="false"`, `[widthMode]="{ type: 'strict' }"` and `(change)="layout.onChange($event)"` on that ST.

~~~html
<detail-page-layout [title]="record.name" parentUrl="/orders" (back)="back()">
  <ng-template #headerTags><nz-tag>{{ record.status }}</nz-tag></ng-template>
  <ng-template #headerInfo>{{ record.reference }}</ng-template>
  <nz-card nzSize="small" [nzTitle]="labels.summary">{{ record.description }}</nz-card>
  <nz-card sidebar nzSize="small" [nzTitle]="labels.progress">{{ record.progress }}</nz-card>
</detail-page-layout>
~~~

Register `canDeactivate: [canLeaveGeexForms]` and `runGuardsAndResolvers: "always"` on each layout route that hosts form dialogs, including public auth layouts. Keep `canLeaveGeexEdit` on editor routes. Both guards share the decision for one navigation. When upgrading, register the layout guard together with the new form options. The guard also covers browser Back while a list stays mounted. A save in progress blocks navigation. On successful navigation, the guard closes a discarded form without a save result. A canceled navigation leaves it editable.

Set `--geex-sticky-top` to the offset below the shell and route tabs. On desktop, the optional sidebar follows the measured page header. On small screens it stacks below the main content. Keep sticky elements in the page scroll container. For short create and edit forms, extend `ModalComponentBase` and open the component with `modal.create(Editor, { record }, Editor.formOptions)`. Keep `nz-form` in the component template. After reading the input record, call the shared configuration method.

~~~ts
this.configureForm({
  title: this.record ? this.text.editTitle : this.text.createTitle,
  dirty: () => this.form.dirty,
  saving: this.mutation.pending,
  disabled: () => this.form.invalid,
  save: () => this.submit(),
});
~~~

For a preview that can change while the dialog is open, pass a static `@ViewChild` reference to an `<ng-template>` as `titleTemplate`. Bind the title to the same reviewed data as the form, using Angular text interpolation for names. Keep `title` as a plain text label for the discard prompt.

The native nz-modal footer calls the same submit method as the form. Work on a local value and call `this.success()` only after validating the mutation result. Closing a changed form prompts for confirmation.

Migrate `#headerExtra` commands to `#headerAction` and delete `filtersInHeader`. Split `[toolbar]` by scope into `[selectedActions]` and `[tableActions]`. Move record creation to `#headerAction`. Remove per-page clear links. Use the [workspace tab template](#页签图标) to show menu icons alongside titles. In a development build, hold Alt while hovering a structural region to inspect its full name. Table cells keep their business tooltips.

After UI initialization, `geex.ui.isMobile()` reads the initial viewport and follows resize events. It uses a height to width ratio of at least 1.5. Size table columns against the available card width, which can also change when a sidebar opens.

## Delon surface

| Export | Role |
|--------|------|
| `BusinessComponentBase` / `RoutedComponent` / `RoutedListComponent` / `RoutedEditComponent` | Page bases (Template Method hooks for override) |
| `ModalComponentBase` / `TreeTableComponentBase` | Modal / tree-table bases |
| `GeexRouter` / `GeexReuseTabStrategy` | Router + reuse-tab harden |
| `ListPageLayoutComponent` / `DetailPageLayoutComponent` / `EditPageLayoutComponent` | List, detail and routed editor |
| `GeexPageHeaderComponent` / `GeexFilterBarComponent` / `GeexTabsDirective` | Compact header, expandable filters and tab title |
| `ModalComponentBase.configureForm` | Native nz-modal actions for short forms |
| `rison` | Query-param encoding |
| `GEEX_*` tokens | Host i18n / permission / HTTP injection |

Implement `loadPage` on each routed list. Override the other protected methods only when the default behavior needs to change. See [batch operations](#batch-operations-in-v11) for per-operation validation.

| Base class | Protected method | Purpose |
| --- | --- | --- |
| `RoutedComponent` | `handleRouteReload()` | Customize route reloads. |
| `RoutedListComponent` | `loadPage(params)` (abstract) | Return the requested page and total count. |
| `RoutedListComponent` | `onTableCheckbox(args)` | Receive each checkbox event once. Call `super.onTableCheckbox(args)` before reading `selection.rows()`. |
| `RoutedListComponent` | `onTablePage(args)` | Handle changes to the page or page size. |
| `RoutedListComponent` | `onTableSort(args)` | Apply the table's sort order. |
| `ModalComponentBase` | `afterClose(result)` | Receive the final `NzModalRef` result once after the dialog actually closes. |
| `TreeTableComponentBase` | `getNodeKey(node)` | Identify a tree node. |

### Extension contracts in 11.0

- Import `Tenant` from `@geexcode/geex-extensions-multi-tenant`. Register authorization guards from the authorization package.
- Use `passwordDigest` at each password request boundary, including creation, registration, login, linking, reset and change. Pass the original text exactly once. This preserves the existing server representation.
- For attachments, register `provideGeexBlobStorage()` and call `attachBlob(geex.blobStorage, file, fileName, storageType)`. For an explicit new upload call `geex.blobStorage.create`. Use the extension's typed `list` and `delete` methods. Remove host-owned Blob documents, document tokens and duplicated upload queries. Unbinding an attachment alone keeps the object.
- Use `ManagedMessage.revision` for admin edits, sending and deletion. For read acknowledgments send each `ReceivedMessage.receipt` with its original `id` and `generation`. A redelivery can reuse a message ID. Use the delivery identity for selection.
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
  { path: "edit/:id", component: EditPage, canDeactivate: [canLeaveGeexEdit], data: { tab: { reuse: "path" } } },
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

升级时将旧的 `data: { singleton: true }` 改为 `data: { tab: { reuse: "path" } }`. 旧值为 `false` 时按页面用途选择 `full` (按完整 URL 区分) 或 `none` (不复用). `geex check` 会指出仍需迁移的位置.

查询参数名称排序后生成标签key, 完整URL独立记录最近一次成功导航. 菜单默认规则只作用于精确菜单目标, 编辑/详情子路径按各自规则处理. 按实体 ID 编辑时, 将 ID 放在路径中并显式声明 `tab: { reuse: "path" }`. 当页面只声明路径参数时, 重新打开相同 ID 的链接应保留未提交的表单. 例如角色编辑页从详情查询读取记录名, 列表打开 `edit/:id`.

### 页签图标

在宿主布局中引入 `GeexTabMenuDirective` / `GeexTabsDirective` 和 `NzIconModule`, 在 Delon 的 `titleRender` 中分别绑定两端.

```html
<layout-default-nav geexTabMenu></layout-default-nav>
<reuse-tab geexTabs #reuseTab #tabs="geexTabs" [titleRender]="tabTitle" [tabMaxWidth]="196"></reuse-tab>
<ng-template #tabTitle let-item>
  @if (tabs.prefixIcon(item); as prefixIcon) { <i nz-icon [nzType]="prefixIcon" class="geex-tab-prefix" aria-hidden="true"></i> }
  <span>{{ item.title }}</span>
  @if (tabs.suffixIcon(item); as suffixIcon) { <i nz-icon [nzType]="suffixIcon" class="geex-tab-suffix" aria-hidden="true"></i> }
</ng-template>
<router-outlet (activate)="reuseTab.activate($event)" (attach)="reuseTab.activate($event)"></router-outlet>
```

前缀表示业务入口. 在菜单配置一次 `icon: "anticon-user"`, `/identity/user?page=2` 和 `/identity/user/edit/4` 都会显示用户图标. 页签按完整路径段匹配最长菜单路径, 忽略查询和片段. 若命中项没有图标, 则页签只取其直接父级的图标. 无匹配或图片/SVG/CSS 类/iconfont 等非 NG-ZORRO 图标会留空. 页签复用仍按[标签路由](#标签路由)的精确菜单匹配规则执行.

后缀表示页面类型. 标准布局自动提供类型, 独立使用 `geex-page-header` 的页面可通过 `pageType` 指定类型.

| 布局 | 形态 | 默认后缀 |
| --- | --- | --- |
| `list-page-layout` | 列表 | `unordered-list` |
| `edit-page-layout` | 新建, `[recordName]="null"` | `plus` |
| `edit-page-layout` | 编辑, 传入已保存的记录名或省略 `recordName` | `edit` |
| `detail-page-layout` | 详情 | `file-text` |

同一张表单可以绑定 `[recordName]="entity ? entity.name : null"`. 后缀和关闭图标共用正文色 `@text-color` (默认 `#303D56`). 当可关闭的页签被悬停或获得键盘焦点时, 关闭图标在原位替换后缀. 无悬停能力的设备优先显示关闭入口. 不可关闭的页签保留后缀.

| 路由配置 | 显示结果 |
| --- | --- |
| 不配置图标 | 前缀随菜单, 后缀随布局 |
| `data: { prefixIcon: "team" }` | 只替换业务图标 |
| `data: { suffixIcon: "upload" }` | 只替换类型图标 |
| `data: { prefixIcon: false, suffixIcon: false }` | 只显示标题, 保留关闭操作 |

从 11.0.1 升级时, 将布局的 `tabs.icon(item)` 改为上面的双图标模板. 移除为标准操作重复配置的 `data.pageIcon`. 自定义图标按用途迁至 `data.prefixIcon` 或 `data.suffixIcon`. 旧的 `pageIcon: false` 可按上表示例关闭两端. 已安装的业务模块和宿主布局需同步修改.

### 打开与关闭

```ts
await this.tabs.open(["/identity/user/edit", user.id]);
```

`open` 将来源的完整 URL 记录到 `history.state`. 当守卫允许并成功返回时, `closeCurrent` 才移除当前标签. `refreshOrigin` 使来源页面重新加载. 直接进入的页面没有来源时使用 `fallbackUrl`. 标准编辑页按 `listPermission` 选择列表或宿主首页. 目标路由仍需执行自己的守卫. `openMenu` 的纯路径入口恢复已有标签的最新 URL, 传入查询串或片段时使用指定地址. 普通 Router 导航及浏览器前进/后退按请求地址执行.

在有多份草稿的详情页, 页面按各区段的已保存值计算 `dirty`, 通过 `saving` 表示正在提交. 在字段初始化时使用 `readonly canLeave = injectGeexCanLeave(this)` 接入和标准编辑页相同的确认逻辑. `RoutedEditComponent` 已接入该机制. 若需要自定义确认标题, 可重写 `unsavedConfirmTitle` 访问器. 完整项目模板中的审批详情示例位于 `src/app/modules/approval-flows/pages/inbox/detail.page.ts`.

在标签栏使用 `<reuse-tab geexTabs>`. 编辑页路由配置 `canDeactivate: [canLeaveGeexEdit]`. 使用 `urlUpdateStrategy: "deferred"` 和 `canceledNavigationResolution: "computed"` 保持取消导航时的地址一致.

- 当异步查询发现记录不存在时, 路由编辑页应调用 `this.close()`. 直接使用标签服务的页面应调用 `this.tabs.closeCurrent({ source: this.route, fallbackUrl })`. 若来源页已经切到后台, 则服务只关闭该实例对应的无未保存更改且未在保存的标签.
- 切换可复用标签时, 框架保留表单输入. 关闭未修改的后台标签时, 当前页面保持不变.
- 关闭有未保存更改的后台标签时, 框架先显示对应编辑页, 再提示是否放弃更改. 默认聚焦"继续编辑". 选择继续编辑时, 编辑页保留输入. 选择"放弃更改"时, 框架返回发起关闭的页面, 成功后才移除对应页签.
- 批量关闭时, 框架按标签顺序逐个确认. 取消时停止处理后续标签. 已关闭的标签保持关闭.
- 保存期间尝试关闭时, 框架提示正在保存并保留标签. 请求结束后可以重试.
- 关闭当前编辑页或通过浏览器返回时, 路由守卫检查未保存的内容.

主出口内已挂载的页面可使用空路径, 例如 `{ path: "", component: UserListPage }`. 空路径重定向和无组件分组由路由器处理. 当切回仍在缓存中的列表时, 页面应保留未应用的筛选草稿. 当用户关闭该标签后再次打开时, 页面应从地址恢复已应用条件.

扩展标题解析时继承 `GeexReuseTabService`. 组件的title更新使用Router当前地址确定归属; 缓存页面仅在活动且参数变化或明确forceReload时重新加载.
