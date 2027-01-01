import assert from "node:assert/strict";
import fs from "node:fs";
import { it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import "@angular/compiler";
import { AbstractControl, FormBuilder, FormControl, FormGroup, Validators } from "@angular/forms";
import { ActivatedRouteSnapshot, DefaultUrlSerializer, NavigationEnd, NavigationCancel, NavigationError, NavigationSkipped, UrlTree } from "@angular/router";
import { Subject, filter, firstValueFrom, of, take } from "rxjs";
import { match } from "ts-pattern";
import rison from "../../rison/rison.js";
import { addDays, startOfDay } from "date-fns";
import { signal, computed, untracked, ViewEncapsulation } from "@angular/core";
import { createWatch } from "@angular/core/primitives/signals";
import { cloneDeep, escape, isEqual } from "lodash-es";

function load(file, stubs, globals = {}) {
  const source = fs.readFileSync(new URL(file, import.meta.url), "utf8");
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true },
  });
  const exports = {};
  vm.runInNewContext(outputText, { ...globals, exports, Object, require: () => stubs });
  return exports;
}

const { geexI18nPacks } = load("../../i18n/geex-i18n-packs.ts");

it("SF field translations update mounted widgets without replaying formData or emitting edits", () => {
  let labels, calls = 0;
  const form = { rootProperty: {}, getProperty: p => p === "/name" ? field : null };
  const field = { schema: { readOnly: true }, ui: { widget: "custom" }, value: "draft", widget: {
    detectChanges(onlySelf) { assert.equal(onlySelf, true); calls++; },
  } };
  const { GeexFieldTextDirective } = load("./field-text.directive.ts", {
    Directive: () => type => type, inject: () => form, input: { required: () => () => labels }, escape,
  });
  const binding = new GeexFieldTextDirective();
  for (const title of ["名称", "Name", "名称"]) {
    labels = { name: { title, placeholder: title + "...", description: "<" + title + ">" } };
    binding.ngDoCheck();
    binding.ngDoCheck();
    assert.equal(field.schema.title, title);
    assert.equal(field.ui.placeholder, title + "...");
    assert.equal(field.ui._description, "&lt;" + title + "&gt;");
    assert.equal(field.value, "draft");
    assert.equal(field.schema.readOnly, true);
    assert.equal(field.ui.widget, "custom");
  }
  form.rootProperty = {};
  binding.ngDoCheck();
  assert.equal(calls, 4);
});

it("refreshes visible SF errors in place without showing untouched errors or revalidating", () => {
  const labels = { email: { title: "Email" }, password: { title: "Password" } };
  const errors = [{ keyword: "required", message: "必填" }];
  const calls = [];
  const form = { rootProperty: {}, getProperty: name => ({
    schema: {}, ui: {}, errors,
    widget: { showError: name === "/email", detectChanges() {} },
    setErrors(value) { assert.deepEqual(value, errors); calls.push(name); },
    updateValueAndValidity() { assert.fail("unexpected validation"); },
  }) };
  const { GeexFieldTextDirective } = load("./field-text.directive.ts", {
    Directive: () => type => type, inject: () => form, input: { required: () => () => labels }, escape,
  });
  const binding = new GeexFieldTextDirective();
  binding.ngDoCheck();
  binding.ngDoCheck();
  assert.deepEqual(calls, ["/email"]);
});

const { isRouteActive } = load("../router/geex-tab.service.ts", { Injectable: () => type => type });
const { requireListPage, IncompleteListPageError } = load("./list-page.ts");
const selectionModule = load("./list-selection.ts", { signal, computed, untracked, isEqual, requireListPage, IncompleteListPageError });
const { GeexListSelection } = selectionModule;

const { GeexEditConflict } = load("../../edit-conflict.ts", { signal });
const drafts = load("../../mutation-draft.ts");
const changes = load("../../extensions/form-changes.ts", { cloneDeep, isEqual });
load("../../extensions/angular.extension.ts", { ...changes, Router: class {}, signal, ActivatedRouteSnapshot, AbstractControl, FormBuilder, FormControl });
const { EditPageLayoutComponent } = load("../layout/edit-page-layout.component.ts", {
  ...changes, ...drafts, Component: () => type => type, GeexPageLayout: class {}, ViewEncapsulation,
  inject: token => token ?? {}, viewChild: () => () => undefined, DestroyRef: { destroyed: false },
  signal, computed, input: Object.assign(signal, { required: () => signal(undefined) }),
  output: () => ({ emit() {} }), afterRenderEffect() {},
});

it("tracks wrapped actions by border-box height until the layout is destroyed", () => {
  const node = { offsetHeight: 47 };
  const sizes = [];
  let update;
  class ResizeObserver {
    constructor(callback) { update = callback; }
    observe(target, options) {
      assert.equal(target, node);
      assert.equal(options.box, "border-box");
    }
    disconnect() { update = undefined; }
  }
  const { observeBlockSize } = load("../layout/observe-block-size.ts", {}, { ResizeObserver });
  const stop = observeBlockSize(node, n => sizes.push(n));
  update([{ borderBoxSize: [{ blockSize: 68.5 }] }]);
  update([{}]);
  assert.deepEqual(sizes, [68.5, 47]);
  stop();
  assert.equal(update, undefined);
});

for (const kind of ["edit", "detail"]) {
  it("reserves space for the " + kind + " layout when the host has no ResizeObserver", () => {
    const style = {
      setProperty(key, value) { this[key] = value; },
      removeProperty(key) { delete this[key]; },
    };
    const viewChild = () => () => ({ nativeElement: { offsetHeight: 63 } });
    viewChild.required = viewChild;
    const lifetime = { onDestroy(cleanup) { this.cleanup = cleanup; } };
    const bindings = {
      ...load("../layout/observe-block-size.ts"),
      Component: () => type => type, GeexPageLayout: class {}, ViewEncapsulation,
      ElementRef: { nativeElement: { style } }, DestroyRef: lifetime, inject: token => token,
      signal, computed, viewChild, input: Object.assign(signal, { required: () => signal(undefined) }),
      output: () => ({}), afterRenderEffect: run => run(fn => lifetime.onDestroy(fn)), afterNextRender: run => run(),
    };
    const components = load("../layout/" + kind + "-page-layout.component.ts", bindings);
    const Layout = components.EditPageLayoutComponent ?? components.DetailPageLayoutComponent;
    new Layout();
    assert.equal(style[kind === "edit" ? "paddingBlockEnd" : "--geex-header-height"], "63px");
    lifetime.cleanup();
  });
}

function page(kind, invalidation, dictionary = geexI18nPacks["zh-cn"], RoutedComponent = class {}) {
  const { confirmDiscard } = load("./form-modal.ts", { escape, firstValueFrom });
  const { injectGeexCanLeave } = load("../router/geex-tab.service.ts", {
    Injectable: () => type => type, inject: token => token, confirmDiscard, GEEX_I18N: dictionary,
    Router: { get url() { return instance.router.url; } },
    ReuseTabService: { get: url => instance.reuseTabSrv?.get(url) },
    NzModalService: { confirm: dialog => ({ afterClose: of(instance.nzModalSrv.confirm(dialog)) }) },
    NzMessageService: { info: text => instance.msgSrv.info(text) },
  });
  const exports = load(`./routed-${kind}.component.base.ts`, {
    ...drafts, effect: run => run(() => {}),
    NavigationEnd, NavigationCancel, NavigationError, NavigationSkipped, filter, firstValueFrom,
    RoutedComponent, GeexEditConflict, ...changes, viewChild: () => () => undefined, ...selectionModule, requireListPage, IncompleteListPageError, signal, computed, cloneDeep, injectGeexCanLeave, isEqual, addDays, startOfDay, isRouteActive,
    Component: () => type => type, takeUntilDestroyed: () => {},
    ListInvalidation: "list", GeexTabPolicy: "policy", GEEX_I18N: "dictionary",
    inject: token => token === "dictionary" ? dictionary
      : token === "list" ? invalidation ?? { saved: { pipe: () => ({ subscribe() {} }) } }
      : token === "policy" ? { key: url => url.split("?")[0] } : {},
  });
  const Page = exports.RoutedListComponent ?? exports.RoutedEditComponent;
  const instance = new Page();
  instance.loading ??= signal(false);
  instance.routeLoadFailed ??= signal(false);
  instance.I18N = dictionary;
  instance.msgSrv = { warning() {}, error: message => assert.fail(message) };
  if (kind === "edit") {
    instance.route = { children: [] };
    instance.router = {
      routerState: { root: { children: [instance.route] } }, currentNavigation: () => null,
      createUrlTree: ([path]) => path, serializeUrl: path => path,
    };
    instance.params = signal({});
    instance.reuseTabSrv = { get: () => ({ title: { text: "新建任务" } }) };
    instance.closed = [];
    instance.tabs = { closeCurrent: options => instance.closed.push(options) };
    instance.beforeOnRouted();
  }
  return instance;
}

it("notifies a zoneless editor when conflict recovery replaces the form under an unchanged title", async () => {
  const editor = page("edit");
  const original = editor.entity = { id: "a", name: "Order", amount: 10, revision: "first" };
  const form = amount => new FormGroup({ amount: new FormControl(amount) });
  editor.bindForm(form(original.amount));
  const draft = editor.entityForm;
  draft.controls.amount.setValue(11);
  draft.markAsDirty();
  const visible = computed(() => editor.entityForm);
  assert.equal(visible(), draft);
  let answer = false;
  editor.mutation = { confirmRefresh: async () => answer };
  const current = { ...original, amount: 12, revision: "second" };
  await editor.rejectEdit(original, async () => current, value => {
    editor.entity = value;
    editor.bindForm(form(value.amount));
  });
  assert.equal(visible().value.amount, 11);
  assert.equal(editor.editConflict.has(draft), true);
  answer = true;
  await editor.editConflict.retry(draft);
  assert.equal(editor.entity.revision, "second");
  assert.equal(visible().value.amount, 12);
  assert.equal(visible(), editor.entityForm);
  assert.equal(visible().pristine, true);
  assert.equal(editor.editConflict.has(draft), false);
});

it("uses a committed revision on the next edit only if the complete saved detail still matches", async () => {
  const editor = page("edit");
  const record = { id: "1", name: "Saved", revision: "seen" };
  editor.entity = record;
  let reads = 0;
  const conflicts = [];
  editor.msgSrv.error = text => assert.equal(text, editor.I18N.Geex.editLoadFailed);
  const changed = async latest => { conflicts.push(latest); };
  let current;
  const read = async id => {
    assert.equal(id, "1");
    reads++;
    return current;
  };
  const version = () => editor.revisionForEdit(editor.entity, read, changed);
  assert.equal(await version(), "seen");
  assert.equal(reads, 0);
  editor.rememberSaved(record);
  for (current of [null, { ...record, revision: "" }, { ...record, id: "another" }]) {
    assert.equal(await version(), undefined);
    assert.equal(editor.entity, record);
  }
  current = { ...record, revision: "new", name: "Other" };
  assert.equal(await version(), undefined);
  assert.deepEqual(conflicts, [current]);
  current = { ...record, revision: "new" };
  assert.equal(await version(), "new");
  assert.equal(await version(), "new");
  assert.equal(reads, 5);
  editor.rememberSaved(current);
  const pending = version();
  editor.entity = record;
  assert.equal(await pending, undefined);
  assert.equal(editor.entity, record);
});

it("a notification can confirm a pending save once and only with a non-empty revision", async () => {
  for (const revision of ["", "committed"]) {
    const editor = page("edit");
    const record = { id: "1", name: "Saved", revision: "prior" };
    editor.rememberSaved(record);
    editor.bindForm(changes.withChanges(new FormGroup({ name: new FormControl(record.name) })));
    const draft = editor.entityForm;
    draft.controls.name.setValue("Draft");
    draft.markAsDirty();
    let latest = { ...record, revision };
    editor.editReview = { project: value => value, labels: () => ({ name: "Name" }), allow: () => true,
      read: async () => latest, apply: () => assert.fail("Replaced draft") };
    editor.mutation = { pending: () => false, reviewChanges: async () => "keep" };
    if (!revision) await assert.rejects(editor.checkDataChange(), /revision/);
    else await editor.checkDataChange();
    assert.equal(editor.entity, revision ? latest : record);
    if (revision) {
      assert.equal(editor.editConflict.has(draft), false);
      latest = { ...latest, revision: "another" };
      await editor.checkDataChange();
      assert.equal(editor.editConflict.has(draft), true);
    }
    assert.equal(draft.controls.name.value, "Draft");
  }
});

it("captures each reviewed target before confirmation and prevents retrying a rejected batch", async () => {
  const list = page("list");
  list.params = signal({ pi: 1, ps: 2 });
  const first = { id: "1", revision: "a", priority: 1 };
  const rows = [first, { ...first }, { id: "2", revision: "" }];
  list.data.set(rows);
  let writes = 0, confirms = 0, accept = false;
  list.mutation = {
    pending: () => false,
    conflicted: true,
    confirmAction: async (_, submit) => { confirms++; first.revision = "late"; return submit(); },
    confirmRefresh: async () => accept,
  };
  const apply = () => list.reviewedOperation(rows, async targets => {
    writes++;
    assert.deepEqual(JSON.parse(JSON.stringify(targets)), [{ id: "1", revision: "a" }, { id: "2", revision: "" }]);
    return false;
  }, { title: "Delete?" });
  const invalid = [[{}], [{ id: "A" }], [{ id: "A", revision: "a" }, { id: "A", revision: "b" }]];
  for (const targets of invalid) assert.equal(await list.reviewedOperation(targets, () => assert.fail()), false);
  await apply();
  await apply();
  assert.equal(list.pageConflict.has(rows), true);
  accept = true;
  list.loadPage = async () => ({ items: [{ id: "1", revision: "b" }], totalCount: 1 });
  await apply();
  assert.equal(writes, 1);
  assert.equal(confirms, 1);
  assert.equal(list.data()[0].revision, "b");
});

it("confirms the distinct reviewed targets across pages in the current language", async () => {
  const list = page("list");
  const a = { id: "a", revision: "1" }, b = { id: "b", revision: "2" }, c = { id: "c", revision: "3" };
  list.params = signal({ pi: 2, ps: 2 });
  await list.setPage(list.params(), { items: [c], totalCount: 3 });
  list.selection.check([a, b], [a, b]);
  list.onAllChecked(true);
  const titles = [], writes = [];
  list.mutation = {
    pending: () => false,
    confirmAction: async (title, submit) => { titles.push(title); return submit(); },
  };
  const remove = (rows, title) => list.reviewedOperation(rows, async targets => {
    writes.push(structuredClone(targets));
    return false;
  }, { title });
  await remove(list.selectedData(), "删除?");
  list.I18N = geexI18nPacks["en-us"];
  await remove([a, { ...a }, c], "Delete?");
  await remove([b], "Delete?");
  await remove([c], "Delete C?");
  assert.deepEqual(titles, [
    "删除? (已跨页选择 3 项)", "Delete? (2 selected across pages)", "Delete? (1 selected across pages)", "Delete C?",
  ]);
  assert.deepEqual(writes, [[a, b, c], [a, c], [b], [c]]);
});

it("keeps a version rejected by select all blocked after paging and sorting until refresh", async () => {
  const list = page("list");
  const rows = ["a", "b", "c"].map(id => ({ id, revision: "seen" }));
  list.params = signal({});
  list.loadPage = async ({ pi, sort }) => ({
    items: [sort ? rows[rows.length - pi] : rows[pi - 1]], totalCount: rows.length,
  });
  const show = async (pi, sort) => {
    list.params.set({ pi, ps: 1, sort });
    await list.onRouted(list.params());
  };
  let prompts = 0, refresh = false;
  list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return refresh; } };
  await show(1);
  list.onAllChecked(true);
  await show(2);
  rows[0] = { id: "a", revision: "changed" };
  await list.selection.selectAll(list.data(), list.total(), 1);
  assert.equal(prompts, 1);
  const submit = () => list.reviewedOperation(list.selectedData(), () => assert.fail("Submitted the rejected version"));
  await show(3);
  assert.equal(list.selectedData()[0].revision, "seen");
  await submit();
  assert.equal(prompts, 2);
  await show(1, [{ id: "descend" }]);
  assert.equal(list.selectedData()[0].revision, "seen");
  refresh = true;
  await submit();
  assert.equal(prompts, 3);
  assert.equal(list.selectedData().length, 0);
  await show(1);
  list.onAllChecked(true);
  let submitted;
  await list.reviewedOperation(list.selectedData(), async targets => { submitted = structuredClone(targets); return false; });
  assert.deepEqual(submitted, [rows[0]]);
});

it("retains the edit draft after a missing or mismatched detail and reads again without a write", async () => {
  const edit = page("edit");
  const detail = edit.entity = { id: "1", revision: "seen" };
  const draft = edit.entityForm = { dirty: true };
  edit.mutation = { confirmRefresh: async () => true };
  edit.msgSrv.error = () => {};
  let current;
  await edit.rejectEdit(detail, () => current, value => { edit.entity = value; });
  current = { id: "2", revision: "new" };
  await edit.editConflict.retry(draft);
  assert.equal(edit.editConflict.has(draft), true);
  assert.equal(edit.entity, detail);
  current = { id: "1", revision: "new" };
  await edit.editConflict.retry(draft);
  assert.equal(edit.entity, current);
  assert.equal(edit.editConflict.has(draft), false);
});

it("keeps the original checked revision when paging or sorting reveals an unannounced change", async () => {
  for (const scenario of ["sort", "return", "off-page"]) {
    const list = page("list");
    const rows = [{ id: "a", revision: "original" }, { id: "b", revision: "other" }];
    list.params = signal({});
    list.loadPage = async ({ pi }) => ({ items: [rows[pi - 1]], totalCount: 2 });
    const show = async (pi, sort) => {
      list.params.set({ pi, ps: 1, sort });
      await list.onRouted(list.params());
    };
    let prompts = 0, confirm = false;
    list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return confirm; } };
    await show(1);
    list.onAllChecked(true);
    if (scenario === "return") await show(2);
    rows[0] = { ...rows[0], revision: "new" };
    await show(scenario === "off-page" ? 2 : 1, scenario === "sort" ? [{ name: "ascend" }] : undefined);
    assert.equal(list.selectedData()[0].revision, "original", scenario);
    assert.equal(prompts, 1, scenario);
    await show(1);
    const checked = [...list.data(), rows[1]];
    list.selection.check(checked, checked);
    assert.equal(list.selectedData()[0].revision, "original", scenario);
    assert.equal(list.selectedData()[1].id, "b", scenario);
    assert.equal(prompts, 1, scenario);
    confirm = true;
    await list.reviewedOperation(list.selectedData(), () => assert.fail("submitted a changed selection"));
    assert.equal(prompts, 2, scenario);
    assert.equal(list.selectedData().length, 0, scenario);
  }
});

it("keeps an off-page revision with the content the operator actually checked", async () => {
  const list = page("list");
  const row = { id: "1", priority: 0, revision: "seen" };
  list.params = signal({});
  list.mutation = { confirmRefresh: async () => false };
  list.selection.check([row], [row]);
  await list.selection.refreshPage([{ id: "2", revision: "r" }], 2, 2, 1,
    async () => ({ totalCount: 1, items: [{ ...row, priority: 2, revision: "later" }] }));
  assert.equal(list.selectedData()[0].revision, "seen");
  assert.equal(list.selectedData()[0].priority, 0);
  assert.equal(list.selection.removedCount, 0);
  await list.selection.refreshPage([{ id: "2", revision: "r" }], 1, 1, 1);
  assert.equal(list.selectedData().length, 0);
  assert.equal(list.selection.removedCount, 1);
});

it("recovers rejected rows only after a complete current read and never navigates behind a modal", async () => {
  const list = page("list");
  const rows = [{ id: "1" }];
  list.data.set(rows);
  list.params = signal({ pi: 1, ps: 20 });
  let accepted = false, reads = 0;
  list.mutation = { confirmRefresh: async () => accepted };
  list.loadPage = async () => ++reads === 1 ? { totalCount: 1 } : { totalCount: 1, items: [{ id: "2" }] };
  list.refresh = () => assert.fail("navigation is guarded during submit");
  assert.equal(await list.rejectPage(rows), false);
  assert.equal(reads, 0);
  accepted = true;
  await list.pageConflict.retry(rows);
  assert.equal(list.pageConflict.has(rows), true);
  assert.equal(list.data(), rows);
  await list.pageConflict.retry(rows);
  assert.equal(list.pageConflict.has(rows), false);
  assert.equal(list.data()[0].id, "2");
  const newer = [{ id: "3" }];
  list.loadPage = async () => {
    list.data.set(newer);
    return { totalCount: 1, items: rows };
  };
  await list.rejectPage(list.data());
  assert.equal(list.data(), newer);
});

it("locks a rejected form during a read and ignores late responses after switching records", async () => {
  const editor = new EditPageLayoutComponent();
  const conflict = new GeexEditConflict();
  const form = new FormGroup({ name: new FormControl("local") });
  const next = new FormGroup({ name: new FormControl("other") });
  editor.form.set(form);
  editor.conflict.set(conflict);
  let writes = 0, reads = 0, release;
  editor.saveAction.set(async () => { writes++; return false; });
  const response = new Promise(resolve => { release = resolve; });
  const rejected = conflict.reject(form, {
    current: () => editor.form() === form,
    confirm: async () => true,
    read: () => { reads++; return response; },
    apply: () => assert.fail("late read"),
  });
  assert.equal(editor.saving(), true);
  await editor.submit();
  await conflict.retry(form);
  assert.equal(reads, 1);
  editor.form.set(next);
  release({ name: "old" });
  await rejected;
  assert.equal(editor.saving(), false);
  assert.equal(writes, 0);
  assert.equal(next.value.name, "other");
  await editor.submit();
  assert.equal(writes, 1);
});

it("keeps the latest page, ignores a late response and keeps selections until the query changes", () => {
  const list = page("list");
  const first = { pi: 1 };
  list.params = signal(first);
  list.setPage(first, { items: [{ id: "a" }, { id: "b" }], totalCount: 17 });
  list.onItemChecked(list.data()[0], true);
  list.onItemChecked({ id: "a" }, true);
  assert.equal(list.selectedData().length, 1);
  assert.equal(list.allSelected(), false);
  list.onAllChecked(true);
  assert.equal(list.allSelected(), true);
  const next = { pi: 2 };
  list.params.set(next);
  list.setPage(next, { items: [{ id: "c" }], totalCount: 23 });
  assert.equal(list.selectedData().length, 2);
  assert.equal(list.selection.acrossPages(), true);
  list.onAllChecked(true);
  list.setPage(first, { items: [] });
  assert.equal(list.total(), 23);
  assert.equal(list.data()[0].id, "c");
  assert.equal(list.selectedData()[2].id, "c");
  list.onAllChecked(false);
  assert.equal(list.selectedData().length, 2);
  list.selection.apply({ pi: 1, status: false });
  assert.equal(list.selectedData().length, 0);
  list.setPage(next, { items: [null, { id: "current" }] });
  assert.equal(list.total(), 1);
  list.setPage(next, { totalCount: 0 });
  assert.equal(list.data().length, 0);
});

it("clears rows and selection on query failure, ignores late failures and allows retry", async () => {
  const list = page("list");
  const first = { pi: 1, ps: 10, name: "a" };
  list.params = signal(first);
  list.setPage(first, { items: [{ id: "1" }], totalCount: 1 });
  list.onAllChecked(true);
  list.loadPage = async () => { throw new Error("offline"); };
  await assert.rejects(list.onRouted(first), /offline/);
  assert.equal(list.total(), 0);
  assert.equal(list.data().length, 0);
  assert.equal(list.selectedData().length, 0);

  const stale = list.onRouted(first);
  const next = { ...first, name: "b" };
  list.params.set(next);
  list.loadPage = async () => ({ items: [{ id: "2" }], totalCount: 1 });
  await list.onRouted(next);
  list.onAllChecked(true);
  await stale;
  assert.equal(list.data()[0].id, "2");
  assert.equal(list.selectedData()[0].id, "2");
});

it("rejects incomplete pages before pagination can navigate or keep a stale selection", async () => {
  const list = page("list");
  const params = { pi: 3, ps: 10 };
  list.params = signal(params);
  const warnings = [];
  list.I18N = geexI18nPacks["zh-cn"];
  list.msgSrv = { error: message => warnings.push(message) };
  for (const value of [null, undefined, {}, { totalCount: 0, items: null }, { items: [], totalCount: -1 }]) {
    list.setPage(params, { items: [{ id: "old" }], totalCount: 21 });
    list.onAllChecked(true);
    list.loadPage = async () => value;
    await assert.rejects(list.onRouted(params), IncompleteListPageError);
    assert.equal(warnings.length, 1);
    assert.equal(warnings.pop(), list.I18N.Geex.listPageFailed);
    assert.equal(list.data().length, 0);
    assert.equal(list.selectedData().length, 0);
    assert.equal(list.params().pi, 3);
  }
});

for (const phase of ["before", "query", "after"]) {
  it(`discards a destroyed page's pending ${phase} callback`, async () => {
    const destroy = [];
    const { RoutedComponent } = load("./routed.component.base.ts", {
      Injectable: () => type => type, BusinessComponentBase: class {}, isRouteActive, signal,
      inject: token => token ?? {}, effect() {}, DestroyRef: { onDestroy: callback => destroy.push(callback) },
    });
    const field = { firstValuePromise: async () => ({}) };
    const route = { params: field, queryParams: field, fragment: field, children: [] };
    const router = { routerState: { root: route }, navigationReload: () => undefined, url: "/tasks" };
    const entered = Promise.withResolvers();
    const pending = Promise.withResolvers();
    const pause = current => {
      if (current !== phase) return;
      entered.resolve();
      return pending.promise;
    };
    const events = [];
    const page = Object.assign(new RoutedComponent(), {
      route, router, params: signal({}), paramsForm: { reset() {} }, title: signal("Tasks"),
      cdr: { markForCheck: () => events.push("render") }, resolve: () => ({}),
      routeErrors: { handleError: () => events.push("error") },
      reuseTabSrv: { set title(value) { events.push(value); } },
      beforeOnRouted: () => pause("before"),
      onRouted() { events.push("request"); return pause("query"); },
      afterOnRouted: () => pause("after"),
    });
    const run = page.handleRouteReload();
    await entered.promise;
    for (const dispose of destroy) dispose();
    if (phase === "query") pending.reject(new Error("late error"));
    else pending.resolve();
    await run;
    assert.deepEqual(events, phase === "before" ? [] : ["request"]);
  });
}

it("reports a route load failure once, releases loading and retries at the same URL", async () => {
  const { RoutedComponent } = load("./routed.component.base.ts", {
    Injectable: () => type => type, BusinessComponentBase: class {}, isRouteActive,
  });
  const field = { firstValuePromise: async () => ({}) };
  const route = { params: field, queryParams: field, fragment: field, children: [] };
  const router = { routerState: { root: route }, navigationReload: () => undefined, url: "/audit?pi=3" };
  const error = new Error("offline");
  const reported = [];
  let count = 0;
  const page = Object.assign(Object.create(RoutedComponent.prototype), {
    route, router, loadId: 0, params: signal({}), paramsForm: { reset() {} }, title: signal(""),
    loading: signal(false), routeLoadFailed: signal(false), cdr: { markForCheck() {} }, resolve: () => ({ pi: 3 }),
    routeErrors: { handleError: cause => reported.push(cause) },
    async onRouted() { if (++count === 1) throw error; },
  });
  await page.handleRouteReload();
  assert.deepEqual(reported, [error]);
  assert.equal(page.loadedUrl, undefined);
  assert.equal(page.loading(), false);
  assert.equal(page.routeLoadFailed(), true);
  await Promise.all([page.retryRouteLoad(), page.retryRouteLoad()]);
  assert.equal(page.routeLoadFailed(), false);
  await page.retryRouteLoad();
  assert.equal(count, 2);
  assert.equal(page.loadedUrl, router.url);
  assert.equal(page.params().pi, 3);
});

it("retains a dirty path-only editor across query and fragment changes and loads different IDs", async () => {
  const { geexTabPath, geexTabKey } = load("../router/geex-tab-policy.ts", {
    DefaultUrlSerializer, UrlTree, Injectable: () => type => type, InjectionToken: class {},
  });
  const { RoutedComponent } = load("./routed.component.base.ts", {
    Injectable: () => type => type, BusinessComponentBase: class {}, isRouteActive, geexTabPath, match,
  });
  const tab = { reuse: "path" };
  const field = { firstValuePromise: async () => undefined };
  const route = {
    params: { firstValuePromise: async () => ({ id: geexTabPath(router.url).split("/").at(-1) }) },
    queryParams: field, fragment: field, children: [], snapshot: { routeConfig: { data: { tab } } },
  };
  const router = { routerState: { root: route }, navigationReload: () => undefined, url: "/edit/42" };
  const visits = [];
  const page = Object.assign(Object.create(RoutedComponent.prototype), {
    route, router, loadId: 0, params: signal({}), paramsForm: new FormGroup({ id: new FormControl() }),
    routeParamsMappings: { id: { position: "pathParams" } }, title: signal(""), loading: signal(false), routeLoadFailed: signal(false),
    cdr: { markForCheck() {} }, routeErrors: { handleError: error => assert.fail(error) },
    onRouted({ id }) { visits.push(id); this.form = new FormControl(id); },
  });
  await page.handleRouteReload();
  page.form.setValue("draft");
  page.form.markAsDirty();
  router.url = "/edit/42?from=list#name";
  assert.equal(geexTabKey(router.url, tab), geexTabKey("/edit/42", tab));
  await page.handleRouteReload();
  assert.equal(page.form.value, "draft");
  assert.equal(page.form.dirty, true);
  router.url = "/edit/43";
  assert.notEqual(geexTabKey(router.url, tab), geexTabKey("/edit/42", tab));
  await page.handleRouteReload();
  assert.deepEqual(visits, ["42", "43"]);
});

for (const decision of ["unselected", "confirm", "decline", "background", "empty"]) {
  it("corrects a vanished page after a notification / " + decision, async () => {
    const list = page("list");
    list.router = { url: "/list?pi=2" };
    list.loadedUrl = list.router.url;
    list.params = signal({ pi: 2, ps: 1 });
    const old = { id: "last", revision: "1" }, first = { id: "first", revision: "2" };
    await list.setPage(list.params(), { items: [old], totalCount: 2 });
    if (decision === "confirm" || decision === "decline") list.selection.check([old], [old]);
    list.mutation = { pending: () => false, confirmRefresh: async () => decision === "confirm" };
    list.loadPage = async ({ pi }) => {
      if (decision === "background") list.router.url = "/elsewhere";
      return { items: pi === 1 && decision !== "empty" ? [first] : [], totalCount: decision === "empty" ? 0 : 1 };
    };
    const visits = [];
    list.navigateWithParams = async next => {
      visits.push(next.pi);
      list.params.set(next);
      await list.onRouted(next);
    };
    await list.checkDataChange();
    if (decision === "decline" || decision === "background") {
      assert.deepEqual(visits, []);
      if (decision === "decline") assert.equal(list.selection.rows()[0].id, old.id);
      else assert.equal(list.loadedUrl, undefined);
    } else {
      assert.deepEqual(visits, [1]);
      assert.equal(list.data()[0]?.id, decision === "empty" ? undefined : first.id);
      assert.equal(list.selection.rows().length, 0);
    }
  });
}

it("returns to the last available page when the current page disappears", async () => {
  const list = page("list");
  list.router = { url: "/list?pi=3" };
  list.loadedUrl = list.router.url;
  const params = { pi: 3, ps: 10, name: "a" };
  list.params = signal(params);
  const requests = [];
  list.navigateWithParams = next => requests.push(next.pi);
  list.loadPage = async () => ({ items: [], totalCount: 19 });
  await list.onRouted(params);
  list.loadPage = async () => ({ items: [], totalCount: 0 });
  await list.onRouted(params);
  list.params.set({ ...params, pi: 1 });
  await list.onRouted(list.params());
  assert.deepEqual(requests, [2, 1]);
});

it("defers the refresh from a completed list action until the originating tab is active", async () => {
  const { RoutedComponent } = load("./routed.component.base.ts", {
    BusinessComponentBase: class {}, Injectable: () => type => type, isRouteActive,
  });
  const route = { children: [] };
  const visits = [];
  const router = {
    routerState: { root: { children: [route] } },
    navigate: async (commands, options) => { visits.push(options); return true; },
  };
  const list = Object.assign(Object.create(RoutedComponent.prototype), {
    router, route, loadedUrl: "/list?pi=2", paramsForm: { value: { pi: 2 } },
    paramsToRouteParams: value => ({ queryParams: value }),
  });
  const action = Promise.withResolvers();
  const completed = action.promise.then(() => list.refresh());
  router.routerState.root.children = [{ children: [] }];
  action.resolve();
  await completed;
  assert.equal(visits.length, 0);
  assert.equal(list.loadedUrl, undefined);
  router.routerState.root.children = [{ children: [] }, route];
  assert.equal(await list.refresh(), true);
  assert.equal(visits.length, 1);
  assert.deepEqual(visits[0].queryParams, { pi: 2 });
  assert.equal(visits[0].relativeTo, route);
  assert.equal(visits[0].forceReload, true);
});

it("defers page correction until the originating list is active again", async () => {
  const list = page("list");
  const params = { pi: 3, ps: 10 };
  list.params = signal(params);
  list.router = { url: "/list?pi=3" };
  list.loadedUrl = list.router.url;
  list.loadPage = async () => ({ items: [], totalCount: 11 });
  list.navigateWithParams = () => assert.fail("a cached list cannot take focus");
  const response = list.onRouted(params);
  list.router.url = "/other";
  await response;
  assert.equal(list.loadedUrl, undefined);
});

it("refreshes selected data from other pages and prunes only after a complete result", async () => {
  const list = page("list");
  const params = { pi: 1, ps: 2 };
  list.params = signal(params);
  list.setPage(params, { items: [{ id: "1" }, { id: "2" }], totalCount: 3 });
  list.onAllChecked(true);
  list.loadPage = async ({ pi }) => {
    assert.equal(pi, 2);
    return { items: [{ id: "2", name: "moved" }], totalCount: 3 };
  };
  await list.setPage(params, { items: [{ id: "1", name: "new" }, { id: "3" }], totalCount: 3 });
  assert.equal(list.selectedData()[1].name, "moved");
  assert.equal(list.selectedData().length, 2);
  assert.equal(list.selectedData()[0].name, "new");
  list.setPage(params, { items: [{ id: "1" }], totalCount: 1 });
  assert.equal(list.selectedData().length, 1);
  assert.equal(list.selection.acrossPages(), false);
  list.setPage(params, { items: [], totalCount: 0 });
  assert.equal(list.selectedData().length, 0);
});

it("refreshes changed selected rows without treating all local records as the visible page", () => {
  const selection = new GeexListSelection();
  const data = [{ id: "a", name: "before" }, { id: "b" }, { id: "c" }];
  selection.check(data, data.slice(0, 2));
  selection.show(data.slice(2));
  selection.reconcile([{ id: "a", name: "after" }, data[2]]);
  assert.equal(selection.rows().length, 1);
  assert.equal(selection.rows()[0].name, "after");
  assert.equal(selection.acrossPages(), true);
  selection.reconcile([]);
  assert.equal(selection.rows().length, 0);
});

async function routedList() {
  const { RoutedComponent } = load("./routed.component.base.ts", {
    Injectable: () => type => type, BusinessComponentBase: class {}, match, isRouteActive, default: rison,
    inject: token => token ?? {}, DestroyRef: { onDestroy() {} }, signal, effect() {}, FormControl, cloneDeep,
  });
  const list = page("list", undefined, undefined, RoutedComponent);
  const defaults = { pi: 1, ps: 10, name: "", sort: null, orgs: [] };
  list.routeParamsMappings = Object.fromEntries(Object.entries(defaults).map(([key, value]) =>
    [key, { position: "queryParams", default: value }]));
  list.fb = new FormBuilder();
  await list.ngOnInit();
  const field = { firstValuePromise: async () => undefined };
  const route = list.route = { children: [], params: field, fragment: field, queryParams: {
    firstValuePromise: async () => new DefaultUrlSerializer().parse(list.router.url).queryParams,
  } };
  const { list: { router } } = queryPage();
  list.router = router;
  router.routerState.root = route;
  router.navigationReload = () => ({ extras: { forceReload: true } });
  const urlFor = router.navigate.bind(router);
  let pending;
  router.navigate = (commands, options) => {
    router.url = urlFor(commands, options);
    return pending = list.handleRouteReload();
  };
  list.cdr = { markForCheck() {} };
  list.routeErrors = { handleError: error => assert.fail(error) };
  list.loadPage = async ({ name, pi, ps }) => {
    const rows = Array.from({ length: 11 }, (_, index) => ({ id: name + index }));
    return { items: rows.slice((pi - 1) * ps, pi * ps), totalCount: rows.length };
  };
  router.url = "/identity/user?name=A";
  await list.handleRouteReload();
  return { list, loaded: () => pending };
}

it("runs the list failure hook once per failed route load", async () => {
  const { list } = await routedList();
  const failure = new Error("offline");
  list.loadPage = async () => { throw failure; };
  list.routeErrors = { handleError: error => assert.equal(error, failure) };
  const cleanup = list.onRouteLoadFailed.bind(list);
  let calls = 0;
  list.onRouteLoadFailed = () => { calls++; cleanup(); };
  await list.handleRouteReload();
  assert.equal(calls, 1);
  assert.equal(list.data().length, 0);
});

it("discards reviewed rows when the next route cannot be decoded, then recovers", async () => {
  const { list } = await routedList();
  const errors = [];
  list.routeErrors = { handleError: error => errors.push(error) };
  const reviewed = { ...list.data()[0], revision: "rev" };
  list.onAllChecked(true);
  assert.ok(list.selectedData().length);
  list.router.url = "/identity/user?name=B&sort=%28";
  await list.handleRouteReload();
  assert.equal(errors.length, 1);
  assert.equal(list.routeLoadFailed(), true);
  assert.equal(list.total(), 0);
  assert.equal(list.data().length, 0);
  assert.equal(list.selectedData().length, 0);
  await list.checkDataChange();
  assert.equal(list.data().length, 0);
  assert.equal(await list.reviewedOperation([reviewed], () => assert.fail()), false);
  list.router.url = "/identity/user?name=B";
  await list.handleRouteReload();
  assert.equal(list.routeLoadFailed(), false);
  assert.equal(list.data()[0].id, "B0");
  assert.equal(list.selectedData().length, 0);
});

it("breaks ties on offset pages without changing the visible sort or its priority", async () => {
  const { list } = await routedList();
  const visible = [{ priority: "ascend" }, { createdOn: "descend" }];
  const defaults = [{ createdOn: "descend" }];
  const id = { id: "descend" };
  const sort = (order, fallback) => JSON.parse(JSON.stringify(list.pageSort(order, fallback)));
  assert.deepEqual(sort(null), [id]);
  assert.deepEqual(sort([], defaults), [...defaults, id]);
  assert.deepEqual(sort(visible, defaults), [...visible, id]);
  assert.deepEqual(visible, [{ priority: "ascend" }, { createdOn: "descend" }]);
  assert.deepEqual(defaults, [{ createdOn: "descend" }]);
  const explicit = [{ id: "ascend" }, { name: "descend" }];
  assert.deepEqual(sort(explicit, defaults), explicit);
  assert.deepEqual(sort(undefined, explicit), explicit);
});

for (const byIds of [false, true]) {
  it("rechecks partial selections after a sort with the same count " + (byIds ? "by ID" : "by page"), async () => {
    const { list, loaded } = await routedList();
    const notices = [], calls = [];
    list.msgSrv = { warning: text => notices.push(text), error: text => assert.fail(text) };
    await list.tableChange({ type: "pi", pi: 2, ps: 10 });
    await loaded();
    list.onAllChecked(true);
    assert.deepEqual([...list.selection.ids()], ["A10"]);
    const rows = Array.from({ length: 11 }, (_, index) => ({ id: index === 10 ? "B" : "A" + index }));
    list.loadPage = async ({ name, pi, ps }) => {
      calls.push(pi);
      assert.equal(name, "A");
      return { items: rows.slice((pi - 1) * ps, pi * ps), totalCount: rows.length };
    };
    if (byIds) list.loadSelectedPage = async (params, ids) => {
      calls.push(...ids);
      assert.equal(params.name, "A");
      return { items: [], totalCount: 0 };
    };
    list.paramsForm.controls.name.setValue("draft");
    await list.tableChange({ type: "sort", sort: { column: { index: "name" }, map: { sort: "name.ascend" } } });
    await loaded();
    assert.equal(list.selectedData().length, 0);
    assert.deepEqual(calls, byIds ? [1, "A10"] : [1, 2]);
    assert.equal(notices.length, 1);
    assert.match(notices[0], /1/);
    const { layout, labels } = createListLayout();
    layout.selection.set(list.selection);
    assert.match(layout.selectionMessageText, /已选择 0 项.*移除 1 条/);
    labels.Geex = geexI18nPacks["en-us"].Geex;
    assert.match(layout.selectionMessageText, /0 selected.*Removed 1/);
    list.onAllChecked(true);
    assert.equal(layout.selectionMessageText, "10 selected");
    assert.deepEqual([...list.selection.ids()], rows.slice(0, 10).map(x => x.id));
    const exports = [];
    layout.messages = { error: text => assert.fail(text) };
    layout.xlsx = { export: options => exports.push(options.sheets[0].data) };
    layout.title = signal("Tasks");
    layout.columns.set([{ index: "id", title: "ID" }]);
    layout.builtIn.set({ _columns: layout.tableColumns() });
    await layout.exportSelected();
    assert.deepEqual(Array.from(exports[0], row => row[0]), ["ID", ...rows.slice(0, 10).map(x => x.id)]);
    await list.selection.selectAll(list.data(), list.total(), 10);
    assert.equal(list.selection.ids().has("B"), true);
    assert.equal(list.selection.ids().has("A10"), false);
  });
}

it("blocks commands until checked IDs are confirmed, discards incomplete, unrelated and superseded batches", async () => {
  for (const outcome of ["incomplete", "wrong", "superseded", "offline", "valid"]) {
    const { list } = await routedList();
    const pending = Promise.withResolvers();
    list.onItemChecked({ id: "elsewhere" }, true);
    list.loadSelectedPage = () => pending.promise;
    const errors = [];
    list.msgSrv = { error: value => errors.push(value) };
    const loading = list.setPage(list.params(), { items: list.data(), totalCount: 11 });
    assert.equal(list.selection.busy(), true);
    assert.equal(list.selectedData().length, 0);
    list.onAllChecked(true);
    assert.equal(list.selection.busy(), true);
    assert.equal(await list.batchOperation({}, () => true, { title: "Complete" }), false);
    if (outcome === "superseded") list.selection.apply({ name: "other" });
    if (outcome === "offline") pending.reject(Error(outcome));
    else pending.resolve({ totalCount: 1, items: outcome === "incomplete" ? [] : [{ id: outcome === "wrong" ? "unexpected" : "elsewhere", name: "latest" }] });
    await loading;
    assert.equal(list.selection.busy(), false);
    assert.equal(list.selectedData().length, outcome === "valid" ? 1 : 0);
    if (outcome === "valid") assert.equal(list.selectedData()[0].name, "latest");
    assert.equal(errors.length, ["incomplete", "wrong", "offline"].includes(outcome) ? 1 : 0);
  }
});

it("reads only off-page IDs in bounded batches and keeps the last known selection private until complete", async () => {
  const { list } = await routedList();
  const params = { ...list.params(), ps: 2 };
  list.params.set(params);
  const selected = Array.from("abcdef", id => ({ id }));
  list.selection.check(selected, selected);
  const batches = [];
  list.loadSelectedPage = async (query, ids) => {
    batches.push([query.pi, query.ps, ...ids]);
    assert.equal(list.selectedData().length, 0);
    const items = ids.filter(id => id !== "d").map(id => ({ id, fresh: true }));
    return { items, totalCount: items.length };
  };
  await list.setPage(params, { items: [{ id: "a" }, { id: "new" }], totalCount: 4000 });
  assert.deepEqual(batches, [[1, 2, "b", "c"], [1, 2, "d", "e"], [1, 1, "f"]]);
  assert.deepEqual([...list.selection.ids()], ["a", "b", "c", "e", "f"]);
  assert.equal(list.selectedData().at(-1).fresh, true);
});

it("keeps header priority in a route roundtrip and restores old bookmarks in stored order", async () => {
  const { list, loaded } = await routedList();
  const sort = async (key, raw) => {
    await list.tableChange({ type: "sort", sort: { column: { index: [key] }, map: { sort: raw } } });
    await loaded();
  };
  await sort("name", "name.ascend");
  await sort("createdOn", "createdOn.descend-name.ascend");
  const first = list.router.url;
  const order = () => JSON.parse(JSON.stringify(list.params().sort));
  assert.deepEqual(order(), [{ name: "ascend" }, { createdOn: "descend" }]);
  await list.tableChange({ type: "pi", pi: 2, ps: 10 });
  await loaded();
  assert.deepEqual(order(), [{ name: "ascend" }, { createdOn: "descend" }]);
  await sort("name", "createdOn.descend");
  await sort("name", "name.ascend-createdOn.descend");
  assert.notEqual(list.router.url, first);
  await list.handleRouteReload();
  assert.deepEqual(order(), [{ createdOn: "descend" }, { name: "ascend" }]);
  assert.equal(list.sortDirection("name"), "ascend");
  assert.equal(list.sortDirection("createdOn"), "descend");
  await sort("name", "");
  assert.equal(order(), null);
  for (const fields of [{ name: "descend" }, { createdOn: "descend", name: "ascend" }]) {
    list.router.url = "/identity/user?sort=" + encodeURIComponent(rison.encode(fields));
    await list.handleRouteReload();
    assert.deepEqual(order(), Object.entries(fields).map(([key, value]) => ({ [key]: value })));
  }
});

it("rechecks identities on refresh even when replacing a selected row keeps the same total", async () => {
  const { list } = await routedList();
  const notices = [];
  list.msgSrv = { warning: text => notices.push(text) };
  list.I18N = geexI18nPacks["zh-cn"];
  await list.selection.selectAll(list.data(), list.total(), 10);
  const current = Array.from({ length: 11 }, (_, i) => ({ id: i === 10 ? "B" : "A" + i, name: "now" }));
  list.loadPage = async ({ pi, ps }) => ({ items: current.slice((pi - 1) * ps, pi * ps), totalCount: current.length });
  await list.refresh();
  assert.deepEqual(Array.from(list.selectedData(), row => row.id), current.slice(0, 10).map(row => row.id));
  assert.equal(list.selectedData()[0].name, "now");
  assert.equal(notices.length, 1);
  assert.ok(notices[0].includes("1"));
  await list.selection.selectAll(list.data(), list.total(), 10);
  assert.equal(list.selectedData().at(-1).id, "B");
});

it("keeps a cancelled refresh from removing a new choice and fails closed on changing page counts", async () => {
  const { list } = await routedList();
  await list.selection.selectAll(list.data(), list.total(), 10);
  let finish;
  list.loadPage = () => new Promise(resolve => { finish = resolve; });
  const refresh = list.setPage(list.params(), { items: list.data(), totalCount: 11 });
  assert.equal(list.selection.busy(), true);
  list.selection.clear();
  list.onItemChecked(list.data()[0], true);
  finish({ items: [{ id: "replaced" }], totalCount: 11 });
  await refresh;
  assert.equal(list.selectedData().length, 1);
  const errors = [];
  list.msgSrv = { error: message => errors.push(message) };
  list.onItemChecked({ id: "gone" }, true);
  list.loadPage = async () => ({ totalCount: 12, items: [] });
  await list.setPage(list.params(), { items: list.data(), totalCount: 11 });
  assert.equal(list.selectedData().length, 0);
  assert.equal(errors.length, 1);
  assert.equal(list.selection.busy(), false);
});

it("preserves draft B and all eleven selected A records until an explicit search", async () => {
  const { list, loaded } = await routedList();
  list.paramsForm.controls.name.setValue("B");
  list.paramsForm.controls.name.markAsDirty();
  await list.selection.selectAll(list.data(), list.total(), list.params().ps);
  const ids = Array.from({ length: 11 }, (_, i) => "A" + i);
  assert.deepEqual(Array.from(list.selectedData(), row => row.id), ids);
  for (const [action, pi, ps] of [
    [() => list.refresh(), 1, 10],
    [() => list.tableChange({ type: "pi", pi: 2, ps: 10 }), 2, 10],
    [() => list.tableChange({ type: "sort", sort: { column: { index: "name" }, map: { name: "ascend" } } }), 1, 10],
    [() => list.tableChange({ type: "ps", pi: 2, ps: 5 }), 1, 5],
  ]) {
    await action();
    await loaded();
    assert.deepEqual([list.params().name, list.params().pi, list.params().ps], ["A", pi, ps]);
    assert.equal(list.data()[0].id, "A" + (pi - 1) * ps);
    assert.equal(list.paramsForm.value.name, "B");
    assert.equal(list.paramsForm.controls.name.dirty, true);
    assert.deepEqual(Array.from(list.selectedData(), row => row.id), ids);
  }
  assert.equal(list.params().sort[0].name, "ascend");
  list.search();
  await loaded();
  assert.equal(list.params().name, "B");
  assert.equal(list.selectedData().length, 0);
  assert.equal(list.data()[0].id, "B0");
  list.reset();
  await loaded();
  assert.deepEqual([list.params().name, list.params().pi, list.params().ps, list.params().sort], ["", 1, 5, null]);
});

it("keeps the draft on batch refresh and page correction, then restores a different direct link", async () => {
  const { list, loaded } = await routedList();
  list.paramsForm.patchValue({ name: "B" });
  list.I18N = geexI18nPacks["zh-cn"];
  list.msgSrv = { success() {} };
  list.onAllChecked(true);
  list.mutation = { confirmBatch: async rows => rows.length === 10 };
  assert.equal(await list.batchOperation({}, () => true, { title: "Apply" }), true);
  assert.equal(list.selectedData().length, 0);
  await list.tableChange({ type: "pi", pi: 4, ps: 10 });
  await loaded();
  assert.deepEqual([list.params().name, list.params().pi, list.paramsForm.value.name], ["A", 2, "B"]);
  list.router.url = "/identity/user?name=C";
  await list.handleRouteReload();
  assert.equal(list.paramsForm.value.name, "C");
  list.paramsForm.controls.orgs.value.push("changed");
  assert.equal(list.params().orgs.length, 0);
});

it("resets pagination for a search or page size change, preserving the filter on refresh", async () => {
  const list = page("list");
  const value = { pi: 6, ps: 10, name: "Supplier" };
  const requests = [];
  list.paramsForm = { value };
  list.params = signal({ ...value, name: "" });
  list.navigateWithParams = params => { list.params.set(params); requests.push(params); };
  list.search();
  await list.tableChange({ type: "pi", pi: 4, ps: 10 });
  await list.tableChange({ type: "ps", pi: 4, ps: 25 });
  assert.deepEqual(requests.map(r => [r.pi, r.ps, r.name]), [[1,10,"Supplier"], [4,10,"Supplier"], [1,25,"Supplier"]]);
});

it("a date-only range covers the first and last local days and preserves picker values", () => {
  const list = page("list");
  const start = new Date(2026, 2, 7, 15, 22);
  const end = new Date(2026, 2, 8, 0, 0);
  const { gte, lt } = list.dateRangeFilter([start, end]);
  assert.equal(+gte, +new Date(2026, 2, 7));
  assert.equal(+lt, +new Date(2026, 2, 9));
  assert.equal(start.getHours(), 15);
  assert.equal(end.getDate(), 8);
  assert.equal(+list.dateRangeFilter([end, end]).lt, +new Date(2026, 2, 9));
  assert.equal(list.dateRangeFilter([start]).lt, undefined);
  assert.equal(list.dateRangeFilter([]).gte, undefined);
});

it("accepts single-sort maps and removes a cleared sort before querying page one", async () => {
  const list = page("list");
  list.defaultParams = { sort: {} };
  list.paramsForm = new FormGroup({ pi: new FormControl(3), sort: new FormControl({}) });
  list.params = signal(list.paramsForm.value);
  const requests = [];
  list.navigateWithParams = params => { list.params.set(params); requests.push(JSON.parse(JSON.stringify(params))); };
  for (const map of [{ createdOn: "descend" }, {}]) {
    await list.tableChange({ type: "sort", sort: { column: { index: ["createdOn"] }, map } });
  }
  assert.deepEqual(requests, [{ pi: 1, sort: [{ createdOn: "descend" }] }, { pi: 1, sort: {} }]);
});

it("keeps sort as one query value when resetting and restoring different sort fields", async () => {
  const list = page("list");
  list.defaultParams = { pi: 1, ps: 10, sort: null };
  list.params = signal(list.defaultParams);
  list.paramsForm = new FormGroup({
    pi: new FormControl(1), ps: new FormControl(10), sort: new FormControl(null),
  });
  const requests = [];
  list.navigateWithParams = params => { list.params.set(params); requests.push(JSON.parse(JSON.stringify(params))); };
  await list.tableChange({ type: "sort", sort: { column: { index: ["name"], indexKey: "name" }, map: { sort: "name.ascend" } } });
  list.reset();
  list.params.set({ pi: 2, ps: 10, sort: [{ createdOn: "descend" }] });
  await list.tableChange({ type: "pi", pi: 3, ps: 10 });
  assert.deepEqual(requests, [
    { pi: 1, ps: 10, sort: [{ name: "ascend" }] },
    { pi: 1, ps: 10, sort: null },
    { pi: 3, ps: 10, sort: [{ createdOn: "descend" }] },
  ]);
});

function queryPage() {
  const serializer = new DefaultUrlSerializer();
  const { RoutedComponent } = load("./routed.component.base.ts", {
    Injectable: () => type => type, BusinessComponentBase: class {}, match, isRouteActive, default: rison,
  });
  const { GeexRouter } = load("../router/geex-router.ts", {
    Injectable: () => type => type, default: rison,
    Router: class {
      createUrlTree([url], { queryParams }) {
        const tree = serializer.parse(url);
        tree.queryParams = queryParams;
        return tree;
      }
    },
  });
  const route = { children: [] };
  const router = Object.assign(Object.create(GeexRouter.prototype), {
    routerState: { root: route },
    navigate(_commands, options) {
      return serializer.serialize(this.createUrlTree(["/identity/user"], options));
    },
  });
  const defaultParams = { username: "", pi: 1, active: undefined, sort: null, org: [], created: [] };
  const routeParamsMappings = Object.fromEntries(Object.entries(defaultParams).map(([key, value]) =>
    [key, { position: "queryParams", default: value }]));
  const paramsForm = new FormGroup(Object.fromEntries(Object.entries(defaultParams).map(([key, value]) =>
    [key, new FormControl(value)])));
  const list = Object.assign(Object.create(RoutedComponent.prototype), { router, route, defaultParams, routeParamsMappings, paramsForm });
  return { list, resolve: url => list.resolve(serializer.parse(url)) };
}

it("distinguishes absent nullable text, the host code and numeric-looking string filters", async () => {
  const { list, resolve } = queryPage();
  list.defaultParams.orgTenant = null;
  list.routeParamsMappings.orgTenant = { position: "queryParams", default: null, type: "string" };
  list.paramsForm.addControl("orgTenant", new FormControl(null));
  assert.equal((await resolve("/identity/user")).orgTenant, null);
  for (const value of ["00123", "robot demo", "2026-12-16", "!t", ""]) {
    const params = await resolve("/identity/user?active=!f&orgTenant=" + encodeURIComponent(value));
    assert.equal(params.orgTenant, value);
    assert.equal(params.active, false);
    list.paramsForm.reset(params);
    assert.equal((await resolve(list.refresh())).orgTenant, value);
  }
});

it("restores direct text filters with spaces and leading zeroes through a refresh", async () => {
  const { list, resolve } = queryPage();
  for (const username of ["robot demo", "00123", "测试 + 01", "role:admin", "(!)", "O'Brien"]) {
    const direct = await resolve("/identity/user?pi=2&username=" + encodeURIComponent(username));
    assert.equal(direct.username, username);
    assert.equal(direct.pi, 2);
    list.paramsForm.reset(direct);
    const restored = await resolve(list.refresh());
    assert.equal(restored.username, username);
    assert.equal(restored.pi, 2);
  }
});

it("round-trips filter text containing double quotes and literal exclamation marks", async () => {
  const { list, resolve } = queryPage();
  for (const username of ['A "B"', '"quoted"', 'x"y!', '!t', 'A ! "B" + 新建']) {
    list.paramsForm.patchValue({ username });
    assert.equal((await resolve(list.refresh())).username, username);
  }
});

it("keeps typed Rison booleans, numbers, objects, arrays and dates on a shared list URL", async () => {
  const { list, resolve } = queryPage();
  const filters = {
    username: "robot demo", pi: 3, active: false, sort: { createdOn: "descend" },
    org: ["00123", "A B"], created: [new Date(2026, 2, 8), new Date(2026, 2, 12)],
  };
  list.paramsForm.patchValue(filters);
  const restored = await resolve(list.refresh());
  assert.deepEqual({ ...restored }, filters);
});

function layoutFor(editor, form) {
  const layout = new EditPageLayoutComponent();
  layout.form.set(form);
  layout.saved.emit = () => editor.onSaved();
  editor.layout = () => layout;
  return layout;
}

function editorWithForm(dictionary, invalidation) {
  const editor = page("edit", invalidation, dictionary);
  const form = new FormBuilder().build({ lines: new FormControl([{ qty: 1 }]) });
  editor.bindForm(form);
  form.value.lines[0].qty = 2;
  form.controls.lines.markAsDirty();
  const layout = layoutFor(editor, form);
  return { editor, form, layout };
}

function tabWorkspace(state = {}) {
  const origin = "/other?filter=open#row";
  const items = [{ url: origin, closable: true }];
  const reuse = {
    items, get: url => items.find(item => item.url === url),
    index: url => items.findIndex(item => item.url === url),
    close(url) { items.splice(this.index(url), 1); return true; },
  };
  const visits = [];
  const router = {
    url: origin, routerState: { snapshot: {} }, events: { pipe: () => ({ subscribe() {} }) },
    async navigateByUrl(url, options) {
      visits.push(url);
      assert.equal(options.replaceUrl, true);
      if (url === this.blocked) return false;
      this.url = url;
      return true;
    },
  };
  const { GeexTabService } = load("../router/geex-tab.service.ts", {
    Injectable: () => type => type, takeUntilDestroyed: () => {},
    Router: router, Location: { getState: () => state }, ReuseTabService: reuse, GeexTabPolicy: { key: url => url }, inject: token => token,
  });
  function add(url, allow, dirty = true) {
    const editor = { dirty, saving: false, canLeave: () => {
      assert.equal(router.url, url);
      return allow;
    } };
    items.push({ url, closable: true, _handle: { componentRef: { instance: editor } } });
    return editor;
  }
  return { tabs: new GeexTabService(), router, visits, origin, add, reuse };
}

function loadingEditor() {
  const workspace = tabWorkspace();
  const { tabs, router, add, reuse } = workspace;
  const editor = page("edit");
  const url = "/list/edit/missing";
  editor.tabs = tabs;
  editor.route = { snapshot: { getResolvedUrl: () => url } };
  Object.defineProperty(editor, "fallbackUrl", { value: "/list" });
  add(url, true, false);
  const item = reuse.get(url);
  item._snapshot = editor.route.snapshot;
  item._handle.componentRef.instance = editor;
  router.url = url;
  router.routerState.root = { children: [editor.route] };
  return { ...workspace, editor, url };
}

it("a late missing-record response closes only its clean detached editor", async () => {
  const { editor, router, origin, url, visits, reuse } = loadingEditor();
  const response = Promise.withResolvers();
  const result = response.promise.then(item => item ?? editor.close());
  router.url = origin;
  router.routerState.root.children = [{ children: [] }];
  response.resolve(null);
  await result;
  assert.equal(router.url, origin);
  assert.deepEqual(visits, []);
  assert.equal(reuse.get(url), undefined);
  assert.ok(reuse.get(origin));
});

it("leaves a new instance at the same URL and a modified detached form untouched", async () => {
  const { editor, router, origin, url, visits, reuse } = loadingEditor();
  router.routerState.root.children = [{ snapshot: {}, children: [] }];
  reuse.get(url)._snapshot = router.routerState.root.children[0].snapshot;
  await editor.close();
  assert.ok(reuse.get(url));
  router.url = origin;
  reuse.get(url)._snapshot = editor.route.snapshot;
  const form = new FormBuilder().build({ name: "original" });
  editor.bindForm(form);
  form.controls.name.setValue("changed");
  form.controls.name.markAsDirty();
  await editor.close();
  assert.ok(reuse.get(url));
  assert.equal(editor.dirty, true);
  assert.deepEqual(visits, []);
});

it("an automatic close leaves a clean background editor with an in-flight save alone", async () => {
  const { editor, router, origin, url, visits, reuse } = loadingEditor();
  const pending = Promise.withResolvers();
  const layout = layoutFor(editor, new FormBuilder().build({ name: "loaded" }));
  layout.saveAction.set(() => pending.promise);
  const saved = layout.submit();
  router.url = origin;
  router.routerState.root.children = [{ children: [] }];
  await editor.close();
  assert.ok(reuse.get(url));
  assert.deepEqual(visits, []);
  pending.resolve(false);
  await saved;
});

it("preserves an active form after blocked back navigation and then returns to its exact origin", async () => {
  const { tabs, editor, router, url, origin, visits, reuse } = loadingEditor();
  tabs.location = { getState: () => ({ geexTab: { url, origin: { key: origin, url: origin } } }) };
  const form = new FormBuilder().build({ name: "original" });
  editor.bindForm(form);
  form.controls.name.setValue("changed");
  form.controls.name.markAsDirty();
  router.blocked = origin;
  await editor.close();
  assert.equal(router.url, url);
  assert.ok(reuse.get(url));
  assert.equal(editor.dirty, true);
  router.blocked = undefined;
  await editor.close();
  assert.equal(router.url, origin);
  assert.deepEqual(visits, [origin, origin]);
  assert.equal(reuse.get(url), undefined);
});

it("renders page types independently for live and detached tabs, respecting route overrides", () => {
  const types = load("../router/tab-page-type.ts", { signal });
  const live = { data: {} };
  const cached = new Map([
    ["/requests/1", { data: {} }],
    ["/requests/2", { data: { suffixIcon: false } }],
    ["/requests/3", { data: { suffixIcon: "upload" } }],
  ]);
  const { GeexTabsDirective } = load("../router/geex-tab.directive.ts", {
    ...types, Directive: () => type => type, inject: token => token, isDevMode: () => false, toSignal: () => signal(),
    MenuService: {}, ReuseTabComponent: {},
    Router: { url: "/requests", routerState: { snapshot: { root: live } } },
    ReuseTabService: { get: url => ({ _snapshot: cached.get(url) }), getTruthRoute: snapshot => snapshot },
  });
  const tabs = new GeexTabsDirective();
  const liveIcon = computed(() => tabs.suffixIcon({ url: "/requests" }));
  assert.equal(liveIcon(), undefined);
  types.tabPageType(live).set("list");
  assert.equal(liveIcon(), "unordered-list");
  for (const route of cached.values()) types.tabPageType(route).set("detail");
  types.tabPageType(live).set("create");
  assert.equal(liveIcon(), "plus");
  types.tabPageType(live).set("edit");
  assert.equal(liveIcon(), "edit");
  assert.equal(tabs.suffixIcon({ url: "/requests/1" }), "file-text");
  assert.equal(tabs.suffixIcon({ url: "/requests/2" }), undefined);
  assert.equal(tabs.suffixIcon({ url: "/requests/3" }), "upload");
  types.tabPageType(live).set(undefined);
  assert.equal(liveIcon(), undefined);
});

it("applies delayed titles and page types only to the active snapshot and restores them after attachment", () => {
  const { tabPageType } = load("../router/tab-page-type.ts", { signal });
  const route = { snapshot: { pathFromRoot: [] }, children: [] };
  const router = { routerState: { root: { children: [route] } }, navigationReload: signal(undefined) };
  const tabs = {};
  const titles = [];
  const input = value => signal(value);
  input.required = () => signal();
  let render;
  const { GeexPageHeaderComponent } = load("../layout/page-header.component.ts", {
    Component: () => type => type, Directive: () => type => type, ViewEncapsulation, computed, input, output: () => ({}),
    toSignal: () => signal(), inject: token => token, effect: fn => { render = fn; },
    isRouteActive, tabPageType, Router: router, ActivatedRoute: route, ReuseTabService: tabs, MenuService: {},
    TitleService: { setTitle: text => titles.push(text) },
  });
  const header = new GeexPageHeaderComponent();
  header.title.set("Edit task");
  header.pageType.set("edit");
  render();
  const initial = route.snapshot;
  assert.equal(tabPageType(initial)(), "edit");
  router.routerState.root.children = [{ children: [] }];
  tabs.title = "Another tab";
  header.recordName.set("Delayed task");
  header.pageType.set("detail");
  render();
  assert.equal(tabPageType(initial)(), "edit");
  assert.equal(tabs.title, "Another tab");
  assert.deepEqual(titles, ["Edit task"]);
  router.routerState.root.children = [route];
  route.snapshot = { pathFromRoot: [] };
  router.navigationReload.set({});
  render();
  assert.equal(tabPageType(route.snapshot)(), "detail");
  assert.equal(tabPageType(initial)(), "edit");
  assert.equal(tabs.title, "Delayed task");
  assert.deepEqual(titles, ["Edit task", "Delayed task"]);
});

it("keeps normal fallback navigation for an active editor with a missing record", async () => {
  const { editor, router, url, visits, reuse } = loadingEditor();
  await editor.close();
  assert.equal(router.url, "/list");
  assert.deepEqual(visits, ["/list"]);
  assert.equal(reuse.get(url), undefined);
});

it("closes a clean tab in place and returns after a confirmed discard to the exact initiating URL", async () => {
  const { tabs, visits, origin, add, reuse } = tabWorkspace();
  add("/clean", false, false);
  add("/edit", true);
  assert.equal(await tabs.close("/clean"), true);
  assert.deepEqual(visits, []);
  assert.equal(await tabs.close("/edit"), true);
  assert.deepEqual(visits, ["/edit", origin]);
  assert.equal(reuse.get("/edit"), undefined);
});

it("stops bulk close on the first cancellation and keeps the remaining forms", async () => {
  const { tabs, router, origin, add, reuse } = tabWorkspace();
  add("/a", true);
  add("/b", false);
  add("/c", true);
  assert.equal(await tabs.closeOthers(origin, true), false);
  assert.equal(router.url, "/b");
  assert.deepEqual(reuse.items.map(item => item.url), [origin, "/b", "/c"]);
});

it("runs the modal hook once on actual close, including native cancellation and route departure", async () => {
  for (const action of ["success", "close", "cancel", "navigation", "external"]) {
    const afterClose = new Subject();
    const requests = [], observed = [];
    let config, discard = false;
    const ref = {
      afterClose, getState: () => 0, getElement: () => ({ inert: false }),
      updateConfig: value => config = value,
      close: result => requests.push(result),
      async triggerCancel() {
        const result = await config.nzOnCancel();
        if (result !== false) this.close(result);
      },
    };
    const { registerModalForm } = load("./form-modal.ts", { NzModalState: { OPEN: 0 } });
    const { ModalComponentBase } = load("./modal.component.base.ts", {
      inject: token => token, NzModalRef: ref, GEEX_I18N: geexI18nPacks["en-us"],
      afterNextRender: render => render(), registerModalForm, escape, signal, take,
      confirmDiscard: async () => discard,
    });
    const modal = new class extends ModalComponentBase {
      afterClose(value) { observed.push(value); }
    }();
    modal.configureForm({ title: "Example", dirty: () => true, saving: () => false, disabled: () => false });
    await config.nzFooter[0].onClick();
    assert.deepEqual(requests, []);
    assert.deepEqual(observed, []);
    discard = true;
    if (action === "success") modal.success("saved");
    if (action === "close") modal.close();
    if (action === "cancel") await config.nzFooter[0].onClick();
    if (action === "navigation") ref.close();
    if (action === "external") ref.close(false);
    const result = action === "success" ? "saved" : action === "external" ? false : undefined;
    assert.deepEqual(requests, [result]);
    assert.deepEqual(observed, []);
    afterClose.next(result);
    afterClose.complete();
    assert.deepEqual(observed, [result]);
  }
});

it("protects independent drafts on a composite page without an editor layout", async () => {
  const { confirmDiscard } = load("./form-modal.ts", { escape, firstValueFrom });
  const prompts = [], warnings = [];
  const { injectGeexCanLeave, cachedEditor } = load("../router/geex-tab.service.ts", {
    Injectable: () => type => type, inject: token => token, confirmDiscard, GEEX_I18N: geexI18nPacks["en-us"],
    Router: { url: "/process" }, ReuseTabService: null,
    NzModalService: { confirm: dialog => {
      const afterClose = new Subject();
      prompts.push({ dialog, afterClose });
      return { afterClose };
    } },
    NzMessageService: { info: text => warnings.push(text) },
  });
  const detail = { dirty: false, saving: false };
  detail.canLeave = injectGeexCanLeave(detail);
  assert.equal(cachedEditor({ componentRef: { instance: detail } }), detail);
  assert.equal(await detail.canLeave(), true);
  detail.saving = true;
  assert.equal(await detail.canLeave(), false);
  assert.equal(warnings.length, 1);
  detail.saving = false;
  detail.dirty = true;
  const pending = Promise.all([detail.canLeave(), detail.canLeave()]);
  assert.equal(prompts.length, 1);
  prompts[0].afterClose.next(undefined);
  assert.deepEqual(await pending, [false, false]);
  const retry = detail.canLeave();
  prompts[1].afterClose.next(prompts[1].dialog.nzOnOk());
  assert.equal(await retry, true);
});

it("guards registered modal drafts until the deciding navigation actually succeeds", async () => {
  const events = new Subject();
  let nav, locked = false, dirty = true, requests = 0, answer = false;
  const router = { events, currentNavigation: () => nav, url: "/org", serializeUrl: url => url };
  const element = { inert: false };
  const closed = [];
  const ref = {
    getState: () => 0, getElement: () => element, afterClose: new Subject(),
    close: result => closed.push(result),
  };
  const dialogs = { openModals: [ref, { close: () => assert.fail("ordinary prompt") }] };
  const { canLeaveGeexForms, registerModalForm, formOptions } = load("./form-modal.ts", {
    Router: router, NzModalService: dialogs, NzModalState: { OPEN: 0 },
    inject: token => token, NavigationEnd, NavigationCancel, NavigationError, NavigationSkipped, filter, take,
  });
  assert.equal(formOptions.modalOptions.nzCloseOnNavigation, false);
  registerModalForm(ref, {
    dirty: () => dirty, saving: () => locked,
    confirm: async () => { requests++; return answer; },
  });
  nav = { id: 1 };
  assert.deepEqual(await Promise.all([canLeaveGeexForms(), canLeaveGeexForms()]), [false, false]);
  assert.equal(requests, 1);
  nav = { id: 12, trigger: "popstate", finalUrl: "/org" };
  assert.equal(await canLeaveGeexForms(), true);
  assert.equal(requests, 1);
  assert.equal(element.inert, false);
  nav = { id: 13, trigger: "popstate", finalUrl: "/org?name=a" };
  assert.equal(await canLeaveGeexForms(), false);
  assert.equal(requests, 2);
  nav = { id: 2 };
  locked = true;
  assert.equal(await canLeaveGeexForms(), false);
  assert.equal(requests, 2);
  locked = false;
  answer = true;
  for (const Type of [NavigationCancel, NavigationError, NavigationSkipped]) {
    nav = { id: nav.id + 1 };
    assert.equal(await canLeaveGeexForms(), true);
    assert.equal(element.inert, true);
    events.next(new NavigationEnd(nav.id - 1, "/wrong", "/wrong"));
    assert.equal(closed.length, 0);
    events.next(new Type(nav.id, "/list", "cancel"));
    assert.equal(element.inert, false);
  }
  nav = { id: 9 };
  dirty = false;
  assert.equal(await canLeaveGeexForms(), true);
  events.next(new NavigationEnd(nav.id, "/other", "/other"));
  assert.deepEqual(closed, [undefined]);
  ref.afterClose.complete();
  nav = { id: 10 };
  assert.equal(await canLeaveGeexForms(), true);
  events.next(new NavigationEnd(nav.id, "/again", "/again"));
  assert.deepEqual(closed, [undefined]);
});

it("only skips leave confirmation for a real switch to a reusable tab", async () => {
  let navigation;
  const router = {
    url: "/edit", routerState: { snapshot: {} }, currentNavigation: () => navigation,
    events: { pipe: () => ({ subscribe() {} }) },
    async navigateByUrl(url, extras) { navigation = { extras }; return true; },
  };
  const bindings = {
    canLeaveGeexForms: () => true,
    Router: router, ReuseTabService: class {}, GeexTabPolicy: { key: url => url }, RouteReuseStrategy: { shouldDetach: x => x.cache },
    Injectable: () => type => type, inject: token => token, takeUntilDestroyed() {}, geexTabKey: url => url,
  };
  const tab = load("../router/geex-tab.service.ts", bindings);
  const service = new tab.GeexTabService();
  service.reuse = { get: () => null };
  await service.activate("/other");
  const editor = { canLeave: () => false };
  assert.equal(await tab.canLeaveGeexEdit(editor, { cache: true }), true);
  assert.equal(await tab.canLeaveGeexEdit(editor, { cache: false }), false);
  navigation = { extras: {} };
  assert.equal(await tab.canLeaveGeexEdit(editor, { cache: true }), false);
  editor.canLeave = () => true;
  assert.equal(await tab.canLeaveGeexEdit(editor, { cache: true }), true);
  assert.equal(navigation.extras.closeCurrentTab, true);
  const { GeexReuseTabService } = load("../router/geex-reuse-tab.service.ts", { ...bindings, ...tab });
  const reuse = Object.assign(Object.create(GeexReuseTabService.prototype), {
    getUrl: snapshot => snapshot.url, policy: { resolve: () => ({ reuse: "full" }) },
  });
  const root = { component: class {}, routeConfig: null };
  const from = { component: class {}, routeConfig: { path: "edit" }, url: "/edit" };
  const record = { ...from, routeConfig: { path: "edit/:id" }, url: "/edit/id" };
  assert.equal(reuse.shouldReuseRoute({ ...root }, root), true);
  assert.equal(reuse.shouldReuseRoute(record, from), false);
  assert.equal(reuse.shouldReuseRoute({ ...record, url: "/edit/other" }, record), false);
});

it("allows a newly opened editor at the last closed URL to detach while respecting exclusions", () => {
  const { GeexReuseTabService } = load("../router/geex-reuse-tab.service.ts", {
    Injectable: () => type => type, ReuseTabMatchMode: { URL: "url" },
    ReuseTabService: class { can() { return false; } },
  });
  const service = Object.assign(Object.create(GeexReuseTabService.prototype), {
    mode: "url", getUrl: route => route.url, isExclude: url => url === "/login",
    policy: { resolve: (url, route) => ({ reuse: route.reuse ?? "full" }) },
  });
  assert.equal(service.can({ url: "/edit" }), true);
  assert.equal(service.can({ url: "/login" }), false);
  assert.equal(service.can({ url: "/edit", reuse: "none" }), false);
  service.mode = "menu";
  assert.equal(service.can({ url: "/edit" }), false);
});

it("caches a mounted empty-path page through componentless parents and ignores inactive outlets", () => {
  const leaf = { component: class {}, routeConfig: { path: "" }, outlet: "primary" };
  const group = { routeConfig: { path: "user", loadChildren() {} }, outlet: "primary" };
  const layout = { component: class {}, routeConfig: { path: "", children: [group.routeConfig] }, outlet: "primary" };
  leaf.pathFromRoot = [{ routeConfig: null }, layout, group, leaf];
  const outlet = { isActivated: true, activatedRoute: { snapshot: leaf } };
  const context = { getContext: name => name === "primary" && ({
    children: { getContext: key => key === "primary" && { outlet } },
  }) };
  const handle = {};
  const { GeexReuseTabStrategy } = load("../router/geex-reuse-tab.strategy.ts", {
    Injectable: () => type => type, PRIMARY_OUTLET: "primary", inject: () => context,
    ReuseTabStrategy: class {
      shouldDetach(r) { return !r.excluded; }
      shouldAttach(r) { return !r.excluded; }
      retrieve(r) { return r.excluded ? null : handle; }
    },
  });
  const strategy = new GeexReuseTabStrategy();
  assert.equal(strategy.shouldDetach(leaf), true);
  outlet.isActivated = false;
  assert.equal(strategy.shouldDetach(leaf), false);
  assert.equal(strategy.shouldAttach(leaf), true);
  assert.equal(strategy.retrieve(leaf), handle);
  outlet.isActivated = true;
  outlet.activatedRoute.snapshot = layout;
  assert.equal(strategy.shouldDetach(leaf), false);
  for (const invalid of [undefined, group, layout, { routeConfig: { path: "", redirectTo: "home" } },
    { ...leaf, outlet: "other" }, { ...leaf, excluded: true }]) {
    assert.equal(strategy.shouldDetach(invalid), false);
    assert.equal(strategy.shouldAttach(invalid), false);
    assert.equal(strategy.retrieve(invalid), null);
  }
});

it("retains an editor if either navigation fails or a different editor takes its place", async () => {
  const { tabs, router, origin, add, reuse } = tabWorkspace();
  const editor = add("/edit", true);
  router.blocked = "/edit";
  editor.canLeave = () => assert.fail("must activate before prompting");
  assert.equal(await tabs.close("/edit"), false);
  router.blocked = origin;
  editor.canLeave = () => true;
  assert.equal(await tabs.close("/edit"), false);
  assert.ok(reuse.get("/edit"));
  router.blocked = undefined;
  router.url = origin;
  editor.canLeave = () => { reuse.get("/edit")._handle = null; return true; };
  assert.equal(await tabs.close("/edit"), false);
  assert.ok(reuse.get("/edit"));
});

it("prompts once and retains nested edits until the router actually leaves", async () => {
  const { editor, form } = editorWithForm();
  let prompts = 0;
  editor.nzModalSrv = { confirm: dialog => {
    prompts++;
    assert.equal(dialog.nzTitle, "新建任务有尚未保存的更改");
    assert.equal(dialog.nzContent, "放弃更改后, 已填写的内容将丢失.");
    assert.equal(dialog.nzCancelText, "继续编辑");
    assert.equal(dialog.nzOkText, "放弃更改");
      assert.equal(dialog.nzClassName, "geex-discard-confirm");
    assert.equal(dialog.nzAutofocus, "cancel");
    assert.equal(dialog.nzCentered, true);
    assert.equal(dialog.nzOkDanger, true);
  } };
  assert.deepEqual(await Promise.all([editor.canLeave(), editor.canLeave()]), [false, false]);
  assert.equal(prompts, 1);
  editor.nzModalSrv = { confirm: dialog => dialog.nzOnOk() };
  assert.equal(await editor.canLeave(), true);
  assert.equal(form.value.lines[0].qty, 2);
  assert.equal(form.getChanges().lines[0].qty, 2);
});

it("can prompt a standalone editor without a tab provider", async () => {
  const { editor } = editorWithForm();
  editor.reuseTabSrv = null;
  editor.nzModalSrv = { confirm: dialog => {
    assert.equal(dialog.nzTitle, "当前页面有尚未保存的更改");
  } };
  assert.equal(await editor.canLeave(), false);
});

it("reads the current dictionary again when reopening the same editor confirmation", async () => {
  let pack = geexI18nPacks["zh-cn"];
  const { editor } = editorWithForm({ get Geex() { return pack.Geex; } });
  editor.reuseTabSrv = null;
  const dialogs = [];
  editor.nzModalSrv = { confirm: dialog => { dialogs.push(dialog); } };
  await editor.canLeave();
  pack = geexI18nPacks["en-us"];
  await editor.canLeave();
  assert.equal(dialogs[0].nzTitle, "当前页面有尚未保存的更改");
  assert.equal(dialogs[1].nzTitle, "This page has unsaved changes");
  assert.equal(dialogs[1].nzContent, "Discarding these changes will erase your input.");
  assert.equal(dialogs[1].nzCancelText, "Keep editing");
  assert.equal(dialogs[1].nzOkText, "Discard changes");
});

it("keeps tab names literal when the host moves the page placeholder", async () => {
  const labels = { ...geexI18nPacks["en-us"].Geex.editDraft, unsavedTitle: "Unsaved changes in {page}" };
  const { editor } = editorWithForm({ Geex: { editDraft: labels } });
  editor.reuseTabSrv = { get: () => ({ title: { text: "<Plan> $&" } }) };
  editor.nzModalSrv = { confirm: dialog => {
    assert.equal(dialog.nzTitle, "Unsaved changes in &lt;Plan&gt; $&amp;");
  } };
  assert.equal(await editor.canLeave(), false);
});

it("uses Angular dirty for a reverted edit and compares only normalized, supplied fields", () => {
  const form = new FormBuilder().build({ name: "A", note: "old", count: 2, done: true, optional: "previous" });
  form.controls.name.setValue("B");
  form.controls.name.markAsDirty();
  form.controls.name.setValue("A");
  assert.equal(form.dirty, true);
  assert.deepEqual({ ...form.getChanges() }, {});
  form.patchValue({ name: " A ", note: "", count: 0, done: false, optional: undefined });
  const project = value => ({ ...value, name: value.name.trim(), note: value.note || null });
  assert.deepEqual({ ...form.getChanges(project) }, { note: null, count: 0, done: false });
  assert.equal(form.getChanges().name, " A ");
  assert.equal(form.dirty, true);
});

it("blocks saving invalid or pending forms and keeps disabled controls unchanged", async () => {
  const { form, layout, editor } = editorWithForm();
  form.addControl("name", new FormControl("", Validators.required));
  form.addControl("fixed", new FormControl({ value: 4, disabled: true }));
  layout.saveAction.set(() => assert.fail("must not submit"));
  await layout.submit();
  form.controls.name.setValue("ok");
  form.markAsPending();
  await layout.submit();
  form.updateValueAndValidity();
  layout.disabled.set(true);
  await layout.submit();
  layout.disabled.set(false);
  layout.saveAction.set(async () => true);
  await layout.submit();
  assert.equal(form.controls.fixed.disabled, true);
  assert.equal(editor.closed.length, 1);
});

it("prevents duplicate saves and prompts with the active dictionary during the request", async () => {
  const { editor, layout, form } = editorWithForm({ Geex: { editDraft: { saving: "同步中" } } });
  const messages = [];
  editor.msgSrv = { info: text => messages.push(text) };
  const done = Promise.withResolvers();
  let submissions = 0;
  layout.saveAction.set(current => {
    submissions++;
    assert.equal(current, form);
    return done.promise;
  });
  const request = layout.submit();
  assert.equal(editor.saving, true);
  await layout.submit();
  assert.equal(submissions, 1);
  assert.equal(await editor.canLeave(), false);
  assert.deepEqual(messages, ["同步中"]);
  done.resolve(false);
  await request;
  assert.equal(editor.saving, false);
  assert.equal(editor.dirty, true);
  assert.equal(form.getChanges().lines[0].qty, 2);
  assert.equal(editor.closed.length, 0);
  layout.saveAction.set(async () => { throw new Error("transport"); });
  await assert.rejects(layout.submit(), /transport/);
  assert.equal(editor.saving, false);
  assert.equal(editor.dirty, true);
  assert.equal(editor.closed.length, 0);
});

for (const [id, fallback, canList] of [[undefined, "../"], ["item", "../../"], [undefined, "/", false], [undefined, "../", true]]) {
  const access = canList === undefined ? "" : canList ? " with list access" : " without list access";
  it("shares the route fallback on cancel and success, refreshes only on success: " + fallback + access, async () => {
    const { editor, layout, form } = editorWithForm();
    editor.params.set({ id });
    if (canList !== undefined) {
      editor.listPermission = "orders_query_orders";
      editor.can = permission => permission === "orders_query_orders" && canList;
    }
    await editor.close();
    assert.equal(editor.closed[0].fallbackUrl, fallback);
    assert.equal(editor.closed[0].refreshOrigin, false);
    layout.saveAction.set(async () => true);
    const closed = Promise.withResolvers();
    editor.tabs.closeCurrent = async options => {
      assert.equal(editor.saving, false);
      assert.equal(editor.dirty, false);
      editor.closed.push(options);
      closed.resolve(await editor.canLeave());
    };
    await layout.submit();
    assert.equal(await closed.promise, true);
    assert.deepEqual({ ...editor.closed[1] }, { source: editor.route, fallbackUrl: fallback, refreshOrigin: true });
    assert.deepEqual({ ...form.getChanges() }, {});
    form.value.lines[0].qty++;
    assert.equal(form.getChanges().lines[0].qty, 3);
  });
}

it("returns to the complete originating tab even without access to the default list", async () => {
  const state = {};
  const { tabs, router, visits, origin, add } = tabWorkspace(state);
  const editor = page("edit");
  editor.listPermission = "orders_query_orders";
  editor.can = () => false;
  editor.tabs = tabs;
  router.url = "/orders/edit";
  router.routerState.root = { children: [editor.route] };
  add(router.url, true, false);
  state.geexTab = { url: router.url, origin: { url: origin, key: origin } };
  await editor.onSaved();
  assert.deepEqual(visits, [origin]);
});

for (const condition of ["rebound", "destroyed"]) {
  it("ignores a late response when the layout is " + condition, async () => {
    const { editor, layout, form } = editorWithForm();
    const done = Promise.withResolvers();
    layout.saveAction.set(() => done.promise);
    const pending = layout.submit();
    const replacement = new FormBuilder().build({ name: "new" });
    if (condition === "rebound") {
      editor.bindForm(replacement);
      layout.form.set(replacement);
      replacement.controls.name.setValue("unsaved");
      replacement.markAsDirty();
    } else layout.lifetime.destroyed = true;
    done.resolve(true);
    await pending;
    assert.equal(form.dirty, true);
    assert.equal(editor.dirty, true);
    assert.equal(editor.closed.length, 0);
    layout.lifetime.destroyed = false;
  });
}

it("closes the clean create tab after a switch that was still in progress at save completion", async () => {
  const { editor, layout } = editorWithForm();
  const { router, tabs, visits, add, reuse } = tabWorkspace();
  editor.tabs = tabs;
  const url = "/list/edit";
  add(url, true);
  Object.assign(reuse.get(url), { _snapshot: editor.route.snapshot = {}, _handle: { componentRef: { instance: editor } } });
  const events = new Subject();
  let completion;
  layout.saved.emit = () => { completion = editor.onSaved(); };
  editor.router.events = events;
  editor.router.currentNavigation = () => ({ id: 1 });
  layout.saveAction.set(async () => true);
  await layout.submit();
  assert.ok(reuse.get(url));
  editor.router.currentNavigation = () => null;
  editor.router.routerState.root = router.routerState.root = { children: [] };
  events.next(new NavigationEnd(1, "/list", "/list"));
  await completion;
  assert.deepEqual(visits, []);
  assert.equal(reuse.get(url), undefined);
});

it("does not interrupt navigation in progress when saving finishes", async () => {
  const { editor, layout } = editorWithForm();
  let completion;
  layout.saved.emit = () => { completion = editor.onSaved(); };
  editor.router.events = new Subject();
  editor.router.currentNavigation = () => ({ id: 1 });
  layout.saveAction.set(async () => true);
  await layout.submit();
  editor.router.currentNavigation = () => null;
  editor.router.events.next(new NavigationCancel(1, "/list", "guard"));
  await completion;
  assert.equal(editor.closed.length, 0);
  assert.equal(editor.dirty, false);
});

it("refreshes only the original list after a confirmed background save without navigating the current tab", async () => {
  const subscriptions = [];
  const saved = { pipe: () => ({ subscribe: cb => subscriptions.push(cb) }), next: key => subscriptions.forEach(cb => cb(key)) };
  const lists = { saved, originKey: "/list" };
  const affected = [];
  for (const path of ["/other", "/list"]) {
    const list = page("list", lists);
    list.loadedUrl = path + "?page=3";
    list.route = {};
    list.handleRouteReload = () => affected.push(path);
  }
  const { editor, layout } = editorWithForm(undefined, lists);
  const { router, tabs, visits, add, reuse } = tabWorkspace();
  editor.tabs = tabs;
  add("/list/edit", true);
  Object.assign(reuse.get("/list/edit"), { _snapshot: editor.route.snapshot = {}, _handle: { componentRef: { instance: editor } } });
  router.routerState.root = { children: [] };
  layout.saveAction.set(async () => false);
  await layout.submit();
  assert.deepEqual(affected, []);
  layout.saveAction.set(async () => {
    lists.originKey = "/other";
    return true;
  });
  await layout.submit();
  assert.deepEqual(affected, ["/list"]);
  assert.equal(editor.dirty, false);
  assert.deepEqual(visits, []);
  assert.equal(reuse.get("/list/edit"), undefined);
});

it("commits all pages together and ignores a stale or incomplete selection", async () => {
  const selection = new GeexListSelection(async pi => ({ items: [{ id: String(pi) }], totalCount: 3 }));
  await selection.selectAll([], 3, 1);
  assert.equal(selection.rows().map(row => row.id).join(), "1,2,3");
  selection.check([{ id: "2" }], []);
  assert.equal(selection.rows().map(row => row.id).join(), "1,3");
  await assert.rejects(selection.selectAll([], 4, 1));
  assert.equal(selection.rows().length, 2);
  const pending = selection.selectAll([], 3, 1);
  selection.clear();
  await pending;
  assert.equal(selection.rows().length, 0);
  assert.equal(selection.busy(), false);
});

it("exports checked business values in table order including computed and rendered cells", () => {
  const { listSheet } = load("../layout/list-export.ts", { deepGet: (row, key) => row[key] });
  const result = listSheet([
    { title: "", type: "checkbox", index: "checked" },
    { title: { text: "名称" }, index: "name", render: "name" },
    { title: "状态", format: row => row.active ? "开" : "关" },
    { title: "进度", exportValue: row => row.rate + "%" },
    { title: "隐藏", index: "secret", exported: false },
    { title: "操作", index: "id", buttons: [{}] },
  ], [{ name: "00123", active: false, rate: 40, secret: 42 }], {});
  assert.deepEqual(JSON.parse(JSON.stringify(result)), [["名称", "状态", "进度"], ["00123", "关", "40%"]]);
});

it("exports Delon enum, tag and badge captions including numeric zero and explicit overrides", () => {
  const { listSheet } = load("../layout/list-export.ts", { deepGet: (row, key) => row[key] });
  const sheet = listSheet([
    { title: "State", index: "state", type: "enum", enum: { 0: "Pending" } },
    { title: "Flag", index: "flag", type: "tag", tag: { A: { text: "Approved" } } },
    { title: "Priority", index: "priority", type: "badge", badge: { L: { text: "Low" } } },
    { title: "Code", index: "flag", type: "tag", tag: { A: { text: "Approved" } }, exportValue: row => row.flag },
  ], [{ state: 0, flag: "A", priority: "L" }], {});
  assert.deepEqual([...sheet[1]], ["Pending", "Approved", "Low", "A"]);
});

it("renders business text literally and preserves explicit HTML, custom cells and built-in types", () => {
  const { layout } = createListLayout();
  layout.columns.set([
    { index: "name" }, { index: "message", className: "text-left" }, { index: "formatted", format: row => row.text },
    { index: "markup", safeType: "html" }, { index: "custom", render: "name" },
    { type: "link" }, { type: "currency" }, { type: "date" }, { type: "yn" }, { type: "tag" }, { buttons: [{}] },
  ]);
  const [checkbox, name, message, formatted, markup, ...others] = layout.tableColumns();
  assert.equal(checkbox.safeType, undefined);
  assert.equal(name.safeType, "text");
  assert.equal(message.safeType, "text");
  assert.equal(formatted.safeType, "text");
  assert.equal(markup.safeType, "html");
  for (const col of others) assert.equal(col.safeType, undefined);
});

it("lets the host theme style the list's info alert in both selection states", () => {
  const read = ext => fs.readFileSync(new URL(`../layout/list-page-layout.component.${ext}`, import.meta.url), "utf8");
  assert.match(read("ts"), /<nz-alert\b[^>]*class="toolbar"[^>]*nzType="info"/);
  for (const [, rules] of read("css").matchAll(/\.toolbar\b[^{]*\{([^}]*)\}/g)) {
    assert.doesNotMatch(rules, /\b(?:color|background(?:-color)?|border(?:-color)?)\s*:/);
  }
});

function createListLayout(loadXlsx = async () => {}, browser = { ResizeObserver: class { observe() {} disconnect() {} } }) {
  const { listSheet } = load("../layout/list-export.ts", { deepGet: (row, key) => row[key] });
  const input = value => signal(value);
  input.required = () => signal(undefined);
  const labels = { ...geexI18nPacks["zh-cn"] };
  const effects = [];
  const { ListPageLayoutComponent } = load("../layout/list-page-layout.component.ts", {
    ...load("../layout/list-column-widths.ts"), GeexListSelection, listSheet, loadXlsx,
    GeexPageLayout: class {}, Component: () => type => type, ViewEncapsulation,
    contentChild: () => signal(undefined), viewChild: () => signal(undefined),
    computed, input, output: () => ({ emit() {} }), inject: () => labels, signal,
    afterRenderEffect(fn) { effects.push(fn); },
  }, browser);
  const layout = new ListPageLayoutComponent();
  const pending = new Set();
  for (const fn of effects) createWatch(fn, watch => pending.add(watch), true).notify();
  return { layout, labels, render() {
    const ready = [...pending];
    pending.clear();
    for (const effect of ready) effect.run();
    return ready.length;
  } };
}

it("notifies a checkbox override once after reconciling only the displayed page", async () => {
  const { list } = await routedList();
  const { layout } = createListLayout();
  const rows = [{ id: "a" }, { id: "b" }, { id: "c" }];
  list.data.set(rows);
  layout.data.set(rows);
  layout.selection.set(list.selection);
  layout.builtIn.set({ list: rows.slice(1) });
  list.selection.check([rows[0]], [rows[0]]);
  const check = list.selection.check.bind(list.selection);
  let changes = 0;
  list.selection.check = (...args) => { changes++; check(...args); };
  const inherited = list.onTableCheckbox.bind(list);
  const notifications = [];
  list.onTableCheckbox = event => {
    inherited(event);
    notifications.push([...list.selection.ids()]);
  };
  layout.tableChange.emit = event => list.tableChange(event);
  layout.onChange({ type: "checkbox", checkbox: [rows[1]] });
  layout.onChange({ type: "checkbox", checkbox: [] });
  assert.deepEqual(notifications, [["a", "b"], ["a"]]);
  assert.equal(changes, 2);
  await list.tableChange({ type: "checkbox", checkbox: [rows[2]] });
  assert.deepEqual(notifications[2], ["c"]);
  assert.equal(changes, 3);
});

it("exports the checked rows across pages without adding later selections while XLSX loads", async () => {
  const pending = Promise.withResolvers();
  const { layout } = createListLayout(() => pending.promise);
  const rows = [{ id: "001" }, { id: "002" }, { id: "003" }];
  const requests = [];
  const saved = [];
  layout.messages = { error: text => assert.fail(text) };
  layout.xlsx = { export: options => saved.push(options) };
  layout.title = signal("Tasks");
  layout.columns.set([{ index: "id", title: "ID" }]);
  layout.selection.set(new GeexListSelection(async (pi, ps) => {
    requests.push([pi, ps]);
    return { items: rows.slice((pi - 1) * ps, pi * ps), totalCount: rows.length };
  }));
  layout.ps.set(2);
  layout.total.set(rows.length);
  layout.data.set(rows.slice(0, 2));
  await layout.selectAll();
  assert.deepEqual(requests, [[1, 2], [2, 2]]);
  layout.data.set(rows.slice(2));
  layout.builtIn.set({ list: layout.tableRows(), _columns: layout.tableColumns() });
  layout.onChange({ type: "checkbox", checkbox: [] });
  assert.equal(layout.selection().acrossPages(), true);
  assert.equal(layout.selectedCount(), 2);
  const result = layout.exportSelected();
  layout.onChange({ type: "checkbox", checkbox: rows.slice(2) });
  pending.resolve();
  await result;
  assert.deepEqual(JSON.parse(JSON.stringify(saved)), [
    { filename: "Tasks.xlsx", sheets: [{ data: [["ID"], ["001"], ["002"]] }] },
  ]);
});

it("clears removed item counts on the next read, filter change, clear and select all", async () => {
  for (const action of ["read", "filter", "clear", "all"]) {
    const { layout } = createListLayout();
    const s = layout.selection();
    const rows = [{ id: "a" }, { id: "b" }];
    s.apply({ name: "old" });
    s.check(rows, rows);
    await s.refreshPage(rows.slice(1), 1, 1, 10);
    assert.match(layout.selectionMessageText, /已选择 1 项.*移除 1 条/);
    if (action === "read") await s.refreshPage(rows.slice(1), 1, 1, 10);
    if (action === "filter") s.apply({ name: "new" });
    if (action === "clear") s.clear();
    if (action === "all") await s.selectAll(rows, 2, 10);
    assert.doesNotMatch(layout.selectionMessageText, /移除/);
  }
});

it("adds a single centered checkbox column and reads the active dictionary", () => {
  const { layout, labels } = createListLayout();
  layout.columns.set([{ index: "name" }]);
  assert.equal(layout.tableColumns()[0].type, "checkbox");
  assert.equal(layout.tableColumns()[0].className, "text-center");
  layout.columns.set([{ type: "checkbox" }]);
  assert.equal(layout.tableColumns().length, 1);
  layout.selection().check([1, 2, 3], [1, 2, 3]);
  assert.equal(layout.selectionMessageText, "已选择 3 项");
  labels.Geex = geexI18nPacks["en-us"].Geex;
  assert.equal(layout.selectionMessageText, "3 selected");
});

it("gives the list room for a full ID, time and value without editing the source columns", () => {
  const { layout } = createListLayout();
  const fields = [
    { index: "id", fixed: "left" }, { index: "createdOn", type: "date" },
    { index: "amount", type: "currency" }, { index: "name" }, { buttons: [{ text: "Edit" }, { text: "Delete" }] },
  ].map(field => Object.freeze(field));
  layout.columns.set(fields);
  const columns = layout.tableColumns();
  const [selection, id, date, amount, name, actions] = columns;
  assert.equal(selection.fixed, "left");
  assert.equal(id.fixed, "left");
  assert.ok(id.width >= 208 && date.width >= 160 && amount.width >= 120);
  assert.ok(name.width >= 160 && actions.width >= 144);
  assert.equal(name.safeType, "text");
  assert.equal(fields[0].width, undefined);
  assert.equal(layout.tableScroll().x, columns.reduce((sum, c) => sum + c.width, 0) + "px");
});

it("reserves a stable action placeholder without guessing which buttons are visible", () => {
  const { layout } = createListLayout();
  layout.columns.set([{ buttons: [{ text: "Edit", icon: "edit" }, { text: "Delete", icon: "delete" }] }]);
  const short = layout.tableColumns().at(-1).width;
  layout.columns.set([{ buttons: [{ text: "Permission details" }, { text: "Reset password" }, { text: "设为默认角色", icon: "edit" }] }]);
  const long = layout.tableColumns().at(-1).width;
  layout.columns.set([{ buttons: [{ text: "Edit" }, { text: "Delete" }], width: 240 }]);
  assert.ok(short >= 104);
  assert.equal(long, short);
  assert.equal(layout.tableColumns().at(-1).width, 240);
});

it("keeps columns stable when ST receives new rows and does not inspect raw fields for sizing", () => {
  const { layout } = createListLayout();
  layout.columns.set([{ index: "title" }, { index: "amount", type: "number" }]);
  const columns = layout.tableColumns();
  layout.data.set([{ get title() { assert.fail("only ST should read this field"); }, amount: 20 }]);
  assert.equal(layout.tableColumns(), columns);
});

it("does not rebind ST column definitions when measured widths or sticky offsets change", () => {
  const { layout, draw } = renderedList();
  layout.columns.set([
    { index: "id", fixed: "left", format: () => assert.fail("only ST formats data") },
    { index: "name", fixed: "left" },
    { buttons: [{ text: "View", iif: () => assert.fail("only ST resolves actions") }], fixed: "right" },
    { index: "status", fixed: "right", width: "72px" },
  ]);
  const definitions = layout.tableColumns();
  draw([16, 45, 30, 42, 53], [[16, 130, 105, 80, 70]]);
  assert.equal(layout.tableColumns(), definitions);
  assert.deepEqual([...layout.tableWidths()], ["32px", "146px", "121px", "96px", "72px"]);
  assert.equal(layout.builtIn()._columns[2]._left, true);
  assert.equal(layout.builtIn()._columns[3]._right, true);
  draw([16, 45, 30, 42, 53], [[16, 79, 50, 116, 70]]);
  assert.equal(layout.tableColumns(), definitions);
  assert.equal(layout.tableScroll().x, "397px");
  assert.equal(definitions[1].width, 224);
});

it("sizes unspecified columns from current page content and visible actions", () => {
  const { layout, draw } = renderedList();
  layout.columns.set([
    { title: "Name", index: "name" },
    { title: "Note", index: "note" },
    { title: "Actions", buttons: [
      { text: "Edit", icon: "edit" },
      { text: "Delete", icon: "delete", iif: item => item.canDelete },
    ] },
  ]);
  layout.data.set([{ name: "admin", note: "short", canDelete: false }]);
  const compact = draw([16, 36, 38, 48], [[16, 45, 42, 60]]);
  layout.data.set([{ name: "a much longer role name for width", note: "x".repeat(80), canDelete: true }]);
  const expanded = draw([16, 36, 38, 48], [[16, 216, 550, 145]]);
  layout.columns.set([{ title: "Name", index: "name", width: 240 }]);
  assert.ok(compact[1] < 180);
  assert.ok(expanded[3] > compact[3]);
  assert.ok(expanded[2] > compact[2]);
  assert.equal(expanded[2], 280);
  assert.deepEqual([...layout.tableWidths()], []);
  assert.equal(layout.tableColumns()[1].width, 240);
});

function renderedList(browser) {
  const { layout, labels, render } = createListLayout(undefined, browser);
  const draw = (headers, rows, visible = headers.map((_, i) => i)) => {
    const columns = layout.tableColumns();
    layout.builtIn.set({ _columns: visible.map(i => ({ ...columns[i] })) });
    const classes = new Set();
    const cell = content => ({
      getBoundingClientRect() {
        assert.ok(classes.has("geex-measure-columns"));
        return { width: content + 16 };
      },
    });
    const table = {
      classList: { add: name => classes.add(name), remove: name => classes.delete(name) },
      querySelectorAll: selector => selector.includes("thead") ? headers.map(cell)
        : rows.map(row => ({ children: row.map(cell) })),
    };
    labels.nativeElement = { ownerDocument: { documentElement: {} }, querySelector: () => table };
    render();
    assert.equal(classes.size, 0);
    return Array.from(layout.tableWidths(), parseFloat);
  };
  return { layout, draw, render };
}

it("measures rendered cells even when the host has no ResizeObserver", () => {
  const { layout, draw } = renderedList({});
  layout.columns.set([{ title: "Name", index: "name" }]);
  assert.deepEqual(draw([16, 40], [[16, 78]]), [32, 94]);
});

it("remeasures a front-paginated ST on loaded without scheduling another measurement for its own result", () => {
  const { layout, draw, render } = renderedList();
  layout.columns.set([{ index: "name" }, { buttons: [{ text: "Edit" }] }]);
  layout.data.set([{ id: "1", name: "A" }, { id: "2", name: "A longer name" }]);
  const rows = [[16, 24, 52]];
  assert.deepEqual(draw([16, 36, 48], rows), [32, 52, 68]);
  assert.equal(render(), 0);
  rows[0] = [16, 138, 172];
  layout.builtIn().list = layout.data().slice(1);
  layout.onChange({ type: "loaded", pi: 2 });
  render();
  const updated = layout.tableWidths();
  assert.deepEqual(Array.from(updated, parseFloat), [32, 154, 188]);
  assert.equal(layout.tableScroll().x, "374px");
  assert.equal(render(), 0);
  layout.onChange({ type: "loaded", pi: 2 });
  render();
  assert.equal(layout.tableWidths(), updated);
});

it("leaves hidden column callbacks to ST and measures only the columns it renders", () => {
  const { layout, draw } = renderedList();
  layout.columns.set([
    { iif: () => false, format: row => row.private.name },
    { title: "Public", index: "name" },
    { acl: "admin", buttons: [{ iif: () => assert.fail("hidden button evaluated") }] },
    { title: "Actions", buttons: [{ text: "Edit" }] },
  ]);
  layout.data.set([{ name: "A" }]);
  const widths = draw([16, 50, 36], [[16, 135, 90]], [0, 2, 4]);
  assert.deepEqual(widths, [32, 151, 106]);
  assert.equal(layout.tableScroll().x, "289px");
});

it("counts the header inset once, caps text and remeasures the new page", () => {
  const { layout, draw } = renderedList();
  layout.columns.set([{ index: "name" }, { index: "note" }, { width: 144 }]);
  layout.data.set([{ name: "a", note: "x".repeat(80) }]);
  assert.deepEqual(draw([16, 60, 40, 30], [[16, 12, 450, 170]]), [32, 76, 280, 144]);
  layout.data.set([{ name: "longer", note: "short" }]);
  assert.deepEqual(draw([16, 60, 40, 30], [[16, 110, 45, 170]]), [32, 126, 61, 144]);
});

it("keeps documented minimum widths when an already rendered table becomes empty", () => {
  const { layout, draw } = renderedList();
  layout.columns.set([{ index: "id" }, { type: "date" }, { type: "currency" }, { index: "name" }]);
  layout.data.set([{ id: "1" }]);
  draw([16, 20, 40, 35, 55], [[16, 72, 100, 70, 80]]);
  layout.data.set([]);
  assert.deepEqual(draw([16, 20, 40, 35, 55], []), [32, 224, 168, 144, 180]);
});

it("preserves scrolling options and explicit widths, including flexible and grouped columns", () => {
  const { layout } = createListLayout();
  layout.columns.set([{ type: "checkbox", width: 36 }, { index: "title", width: "272px", fixed: "left" }]);
  layout.scroll.set({ y: "45vh" });
  assert.equal(layout.tableColumns()[0].fixed, "left");
  assert.equal(layout.tableColumns()[1].width, "272px");
  assert.equal(layout.tableScroll().x, "308px");
  assert.equal(layout.tableScroll().y, "45vh");
  layout.scroll.set({ x: "max-content" });
  assert.equal(layout.tableScroll().x, "max-content");
  layout.scroll.set({});
  layout.columns.set([{ index: "name", width: "40%" }]);
  assert.equal(layout.tableScroll().x, undefined);
  layout.columns.set([{ title: "Order", children: [{ index: "total" }] }]);
  assert.equal(layout.tableScroll().x, undefined);
});

it("aligns selection, status and action columns while preserving ST defaults and explicit alignment", () => {
  const { layout } = createListLayout();
  const columns = [
    { type: "checkbox", fixed: "left" }, { type: "radio" }, { type: "yn" },
    { type: "badge" }, { type: "tag" }, { type: "enum" }, { buttons: [{ text: "View" }] },
    { type: "number" }, { type: "currency" }, { type: "date" },
    { index: "id" }, { index: "name" }, { index: "description" },
    { type: "yn", className: ["text-left", "custom"] }, { index: "total", className: "text-right" },
  ].map(column => Object.freeze(column));
  layout.columns.set(columns);
  const result = layout.tableColumns();
  assert.equal(result.length, columns.length);
  assert.equal(result[0].fixed, "left");
  for (const column of result.slice(0, 7)) assert.equal(column.className, "text-center");
  for (const column of result.slice(7, -2)) assert.equal(column.className, undefined);
  assert.equal(result.at(-2).className, columns.at(-2).className);
  assert.equal(result.at(-1).className, "text-right");
});

it("skips table data when inspecting regions and distinguishes a card from its sidebar", () => {
  const { pageRegion } = load("../layout/page-regions.ts");
  const target = (slot, ...selectors) => ({
    closest(selector) {
      if (selector === "[data-geex-region]") return { getAttribute: () => slot };
      return selector.split(", ").some(part => selectors.includes(part)) ? {} : null;
    },
  });
  assert.equal(pageRegion(target("页体", "td")), undefined);
  assert.equal(pageRegion(target("页体", "th")), undefined);
  assert.equal(pageRegion(target("页头.筛选栏.扩展筛选栏")), "页头.筛选栏.扩展筛选栏");
  assert.equal(pageRegion(target("页体.右侧浮动内容区域", "nz-card", ".ant-card-head-title")), "页体.右侧浮动内容区域.卡片.标题文本");
  assert.equal(pageRegion(target("页体.主要内容区域", "nz-card", ".ant-card-extra")), "页体.主要内容区域.卡片.交互区域");
});

it("cross-page select all never adopts a newer version than the one displayed or previously selected", async () => {
  for (const selectedElsewhere of [false, true]) {
    const list = page("list");
    const visible = [{ id: "a", revision: "a1" }];
    const other = [{ id: "b", revision: "b1" }];
    list.params = signal({ pi: 1, ps: 1 });
    await list.setPage(list.params(), { items: visible, totalCount: 2 });
    if (selectedElsewhere) list.selection.check(other, other);
    const latest = [{ id: "a", revision: selectedElsewhere ? "a1" : "a2" },
      { id: "b", revision: selectedElsewhere ? "b2" : "b1" }];
    list.loadPage = async p => ({ items: [latest[p.pi - 1]], totalCount: 2 });
    let prompts = 0;
    list.mutation = { confirmRefresh: async () => { prompts++; return false; } };
    await list.selection.selectAll(visible, 2, 1);
    assert.equal(prompts, 1);
    assert.equal(list.data()[0].revision, "a1");
    assert.equal(list.selection.rows().some(row => row.revision.endsWith("2")), false);
  }
});

for (const issue of ["changed count", "duplicate ID", "later count change", "later duplicate ID", "later read failure"]) {
  it("blocks a changed revision during select all despite a " + issue, async () => {
    const list = page("list");
    const row = { id: "a", revision: "seen" }, latest = { ...row, revision: "changed" };
    const unseen = { id: "c", revision: "previous page" };
    list.params = signal({ pi: 1, ps: 2 });
    await list.setPage(list.params(), { items: [row, { id: "b" }], totalCount: 3 });
    list.selection.check([unseen], [unseen]);
    list.selection.check(list.data(), [row]);
    let prompts = 0;
    list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
    list.loadPage = async ({ pi }) => {
      if (pi === 1) return {
        items: issue === "duplicate ID" ? [row, latest] : [latest, { id: "b" }],
        totalCount: issue === "changed count" ? 4 : 3,
      };
      if (issue === "later read failure") throw new Error("Unavailable second page");
      return { items: [issue === "later duplicate ID" ? { id: "b" } : unseen], totalCount: issue === "later count change" ? 4 : 3 };
    };
    await list.selection.selectAll(list.data(), 3, 2);
    assert.equal(prompts, 1);
    assert.equal(list.selection.isRejected([row]), true);
    assert.equal(list.selection.isRejected([unseen]), false);
    assert.deepEqual(Array.from(list.selectedData()), [unseen, row]);
    await list.reviewedOperation(list.selectedData(), () => assert.fail("Submitted the rejected version"));
    assert.equal(prompts, 2);
  });
}

it("rejects a missing selection only after select all has read a complete result", async () => {
  const list = page("list");
  const row = { id: "a", revision: "seen" }, selected = { id: "b", revision: "reviewed" };
  list.params = signal({ pi: 1, ps: 1 });
  await list.setPage(list.params(), { items: [row], totalCount: 2 });
  list.selection.check([selected], [selected]);
  let prompts = 0;
  list.mutation = { confirmRefresh: async () => { prompts++; return false; } };
  list.loadPage = async () => ({ items: [row], totalCount: 3 });
  await assert.rejects(list.selection.selectAll(list.data(), 2, 1), IncompleteListPageError);
  assert.equal(prompts, 0);
  assert.equal(list.selection.isRejected([row, selected]), false);
  assert.equal(list.selectedData()[0], selected);
  list.loadPage = async ({ pi }) => ({ items: [pi === 1 ? row : { id: "replacement" }], totalCount: 2 });
  await list.selection.selectAll(list.data(), 2, 1);
  assert.equal(prompts, 1);
  assert.equal(list.selection.isRejected([selected]), true);
  assert.equal(list.selection.isRejected([row]), false);
  assert.equal(list.selectedData()[0], selected);
});

it("ignores a changed revision returned after cancelling select all", async () => {
  const row = { id: "a", revision: "seen" };
  const selection = new GeexListSelection(async () => ({ items: [{ ...row, revision: "changed" }], totalCount: 2 }),
    undefined, () => assert.fail("Prompted after cancellation"));
  const pending = selection.selectAll([row], 2, 1);
  selection.clear();
  selection.check([row], [row]);
  await pending;
  assert.equal(selection.isRejected([row]), false);
  assert.equal(selection.rows()[0], row);
});

it("single-page select all submits the displayed revision without reading a newer one", async () => {
  const list = page("list");
  const row = { id: "a", revision: "seen", name: "visible" };
  list.params = signal({ pi: 1, ps: 10 });
  await list.setPage(list.params(), { items: [row], totalCount: 1 });
  list.loadPage = async () => assert.fail("Unexpected new baseline");
  list.mutation = { pending: () => false, conflicted: false };
  await list.selection.selectAll(list.data(), 1, 10);
  const writes = [];
  await list.reviewedOperation(list.selectedData(), async targets => {
    writes.push(structuredClone(targets));
    return false;
  });
  assert.deepEqual(writes, [[{ id: "a", revision: "seen" }]]);
});

it("changing pages cannot resubmit a rejected off-page selection", async () => {
  const list = page("list");
  const a = { id: "a", revision: "a1" };
  const b = { id: "b", revision: "b1" };
  list.params = signal({ pi: 1, ps: 1 });
  await list.setPage(list.params(), { items: [a], totalCount: 2 });
  list.selection.check([a], [a]);
  let writes = 0, accept = false;
  list.mutation = { pending: () => false, conflicted: true, confirmRefresh: async () => accept };
  const apply = () => list.reviewedOperation(list.selectedData(), async () => { writes++; return false; });
  await apply();
  list.loadSelectedPage = async () => ({ items: [{ ...a, revision: "a2" }], totalCount: 1 });
  list.params.set({ pi: 2, ps: 1 });
  list.loadPage = async () => ({ items: [b], totalCount: 2 });
  await list.setPage(list.params(), await list.loadPage());
  assert.equal(list.selectedData()[0].revision, "a1");
  accept = true;
  await apply();
  assert.equal(writes, 1);
  assert.equal(list.selectedData().length, 0);
});

it("keeps a rejected selection when it becomes visible and ST reports other checks", async () => {
  const list = page("list");
  const original = { id: "a", revision: "a1" };
  const latest = { ...original, revision: "a2" };
  const other = { id: "b", revision: "b1" };
  const next = { id: "c", revision: "c1" };
  list.params = signal({ pi: 1, ps: 2 });
  await list.setPage(list.params(), { items: [original, other], totalCount: 3 });
  list.onItemChecked(original, true);
  const submitted = [];
  let accept = false;
  list.mutation = { pending: () => false, conflicted: true, confirmRefresh: async () => accept };
  const submit = () => list.reviewedOperation(list.selectedData(), async targets => {
    submitted.push(structuredClone(targets));
    return false;
  });
  await submit();
  list.loadSelectedPage = async () => ({ items: [latest], totalCount: 1 });
  list.loadPage = async ({ pi }) => ({ items: pi === 1 ? [latest, other] : [next], totalCount: 3 });
  for (const pi of [2, 1]) {
    list.params.set({ pi, ps: 2 });
    await list.onRouted(list.params());
  }
  assert.equal(list.selectedData()[0].revision, "a1");
  await list.tableChange({ type: "checkbox", checkbox: [latest, other] });
  assert.equal(list.selectedData().map(row => row.revision).join(), "a1,b1");
  await submit();
  assert.deepEqual(submitted, [[original]]);
  accept = true;
  await submit();
  assert.equal(list.selectedData().length, 0);
  list.onItemChecked(latest, true);
  list.mutation.conflicted = false;
  await submit();
  assert.deepEqual(submitted, [[original], [latest]]);
});

it("one review owns the draft, a deferred decision does not grant a write and explicit approval uses exactly the compared version", async () => {
  const editor = page("edit");
  const initial = { id: "a", name: "old", note: "before", revision: "one" };
  let server = { ...initial, name: "remote", note: "other change", revision: "two" };
  const apply = value => {
    editor.entity = value;
    editor.bindForm(changes.withChanges(new FormGroup({ name: new FormControl(value.name), note: new FormControl(value.note) })));
  };
  apply(initial);
  const draft = editor.entityForm;
  draft.controls.name.setValue("mine");
  draft.markAsDirty();
  let prompts = 0, choice = "keep";
  draft.controls.note.setValue("before ");
  editor.editReview = { project: value => ({ name: value.name, note: value.note.trim() }),
    labels: () => ({ name: "Name", note: "Note" }), allow: () => true,
    read: async () => server, apply };
  editor.mutation = { pending: () => false, reviewChanges: async (rows, allowed) => {
    prompts++;
    assert.equal(allowed, true);
    assert.deepEqual(Array.from(rows, r => r.label), ["Name", "Note"]);
    assert.equal(rows[0].draft, "mine");
    assert.equal(rows[0].latest, "remote");
    assert.equal(rows[1].changed, false);
    return choice;
  } };
  await Promise.all([editor.checkDataChange(), editor.checkDataChange()]);
  await editor.checkDataChange();
  assert.equal(prompts, 1);
  assert.equal(editor.editConflict.has(draft), true);
  assert.equal(editor.entity.revision, "one");
  choice = "overwrite";
  await editor.editConflict.retry(draft);
  assert.equal(prompts, 2);
  assert.equal(editor.entity.revision, "two");
  assert.equal(editor.entityForm.value.note, "other change");
  assert.equal(editor.entityForm.value.name, "mine");
  assert.equal(editor.entityForm.dirty, true);
  server = { ...server, revision: "three" };
  const revision = await editor.revisionForEdit(editor.entity, editor.editReview.read, () => assert.fail());
  assert.equal(revision, "two");
});

it("preserves the same unselected snapshot only for an identical notification reread", async () => {
  const list = page("list");
  list.params = signal({ pi: 1, ps: 2 });
  list.mutation = { pending: () => false };
  const a = { id: "a", name: "A", revision: "a1" };
  const b = { id: "b", name: "B", revision: "b1" };
  let items = [a, b], totalCount = 2;
  list.loadPage = async () => ({ items: structuredClone(items), totalCount });
  await list.onRouted(list.params());
  const initial = list.data();
  await list.checkDataChange();
  assert.equal(list.data(), initial);
  await list.onRouted(list.params());
  assert.notEqual(list.data(), initial);
  for (const change of [
    () => { totalCount++; },
    () => { items = [b, a]; },
    () => { a.name = "Renamed"; },
    () => { a.revision = "a2"; },
  ]) {
    const before = list.data();
    change();
    await list.checkDataChange();
    assert.notEqual(list.data(), before);
    assert.deepEqual([...list.data()], items);
    assert.equal(list.total(), totalCount);
  }
});

for (const outcome of ["incomplete", "unrelated", "changed total", "duplicate page", "removed"]) {
  it("distinguishes removed selections from invalid off-page reads on notification and refresh / " + outcome, async () => {
    const list = page("list");
    const row = { id: "a", revision: "a1" }, checked = { id: "b", revision: "b1" };
    list.params = signal({ pi: 1, ps: 1 });
    await list.setPage(list.params(), { items: [row], totalCount: 2 });
    list.selection.check([checked], [checked]);
    let prompts = 0, failures = 0;
    list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
    list.msgSrv.error = () => { failures++; };
    const latest = { id: "a", revision: "a2" };
    list.loadPage = async ({ pi }) => pi === 1 ? { items: [latest], totalCount: 2 }
      : outcome === "changed total" ? { items: [checked], totalCount: 3 } : { items: [latest], totalCount: 2 };
    if (outcome === "unrelated" || outcome === "incomplete" || outcome === "removed") {
      list.loadSelectedPage = async () => ({
        items: outcome === "unrelated" ? [{ id: "other" }] : [],
        totalCount: outcome === "removed" ? 0 : 1,
      });
    }
    if (outcome === "removed") await list.checkDataChange();
    else await assert.rejects(list.checkDataChange(), IncompleteListPageError);
    assert.equal(prompts, outcome === "removed" ? 1 : 0);
    assert.equal(list.data()[0], row);
    assert.equal(list.selectedData()[0], checked);
    await list.onRouted(list.params());
    assert.equal(list.selectedData().length, 0);
    assert.equal(failures, outcome === "removed" ? 0 : 1);
    assert.equal(list.selection.removedCount, outcome === "removed" ? 1 : 0);
  });
}

for (const source of ["current page", "short ID batch", "duplicate ID", "later ID batch", "changed page count"]) {
  it("stops a notification at a changed selection on the " + source, async () => {
    const list = page("list");
    const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" }, c = { id: "c", revision: "c1" };
    const first = source === "current page", latest = { ...b, revision: "b2" };
    const other = { id: "d", revision: "d1" };
    const items = first || source === "short ID batch" ? [a, other] : [a];
    list.params = signal({ pi: 1, ps: items.length });
    await list.setPage(list.params(), { items, totalCount: items.length + 2 });
    list.selection.check([b, c], [b, c]);
    list.selection.check(items, [a]);
    const checked = list.selectedData();
    let prompts = 0, extra = 0;
    list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
    list.loadPage = async ({ pi }) => {
      if (pi === 1) return { items: first ? [{ ...a, revision: "a2" }, other] : items, totalCount: items.length + 2 };
      extra++;
      return { items: [latest], totalCount: 4 };
    };
    if (source !== "changed page count") list.loadSelectedPage = async (_params, ids) => {
      extra++;
      if (first || ids[0] === "c") throw new Error("Later read failed");
      if (source === "short ID batch") return { items: [latest], totalCount: 2 };
      if (source === "duplicate ID") return { items: [b, latest], totalCount: 2 };
      return { items: [latest], totalCount: 1 };
    };
    await list.checkDataChange();
    assert.equal(extra, first ? 0 : 1);
    assert.equal(prompts, 1);
    assert.equal(list.selectedData(), checked);
    assert.equal(list.selection.removedCount, 0);
    for (const row of checked) assert.equal(list.selection.isRejected([row]), true);
    assert.equal(list.selection.isRejected([other]), false);
    await list.reviewedOperation(checked, () => assert.fail("Submitted the rejected version"));
    assert.equal(prompts, 2);
  });
}

for (const source of ["current page", "later page", "selected IDs"]) {
  it("retains each observed rejection across pages without prompting twice / " + source, async () => {
    const list = page("list");
    const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" };
    list.params = signal({ pi: 1, ps: 1 });
    await list.setPage(list.params(), { items: [a], totalCount: 2 });
    list.selection.check([a], [a]);
    let prompts = 0, reads = 0, second = b;
    const first = { ...a, revision: "a2" };
    list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
    list.loadPage = async ({ pi }) => {
      reads++;
      return { items: [pi === 1 ? first : second], totalCount: 2 };
    };
    if (source === "selected IDs") list.loadSelectedPage = async (_, ids) => {
      reads++;
      return { items: [ids[0] === "a" ? first : second], totalCount: 1 };
    };
    await list.checkDataChange();
    list.params.set({ pi: 2, ps: 1 });
    await list.onRouted(list.params());
    list.selection.check([b], [b]);
    reads = 0;
    await list.checkDataChange();
    const unchangedReads = reads;
    assert.equal(list.selection.isRejected([b]), false);
    if (source !== "current page") {
      list.params.set({ pi: 1, ps: 1 });
      await list.onRouted(list.params());
    }
    second = { ...b, revision: "b2" };
    await list.checkDataChange();
    assert.equal(prompts, 1);
    if (source !== "current page") {
      list.selection.check(list.data(), []);
      assert.deepEqual([...list.selectedData()], [b]);
    }
    await list.reviewedOperation([b], () => assert.fail("Submitted the second rejected version"));
    assert.equal(prompts, 2);
    assert.equal(unchangedReads, 1);
  });
}

it("protects a later batch together only when a new selection changes", async () => {
  const list = page("list");
  const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" }, c = { id: "c", revision: "c1" };
  list.params = signal({ pi: 1, ps: 2 });
  await list.setPage(list.params(), { items: [a, b], totalCount: 3 });
  list.selection.check([a, b], [a]);
  let prompts = 0, second = b, third = c;
  list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
  list.loadPage = async ({ pi }) => ({ items: pi === 1 ? [{ ...a, revision: "a2" }, second] : [third], totalCount: 3 });
  await list.checkDataChange();
  for (const pi of [2, 1]) {
    list.params.set({ pi, ps: 2 });
    await list.onRouted(list.params());
    list.selection.check(list.data(), list.data());
  }
  const writes = [];
  const submit = rows => list.reviewedOperation(rows, async targets => { writes.push(...targets.map(row => row.revision)); return false; });
  await list.checkDataChange();
  await submit([b]);
  assert.deepEqual(writes, ["b1"]);
  second = { ...b, revision: "b2" };
  third = { ...c, revision: "c2" };
  await list.checkDataChange();
  assert.equal(prompts, 1);
  list.selection.check(list.data(), []);
  assert.deepEqual([...list.selectedData()], [c]);
  await submit(list.selectedData());
  assert.deepEqual(writes, ["b1"]);
  assert.equal(prompts, 2);
});

it("drops a changed ID batch when the notification is no longer current", async () => {
  const list = page("list");
  const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" };
  list.params = signal({ pi: 1, ps: 1 });
  await list.setPage(list.params(), { items: [a], totalCount: 2 });
  list.selection.check([b], [b]);
  list.mutation = { pending: () => false, confirmRefresh: () => assert.fail("Prompt after cancellation") };
  list.loadPage = async () => ({ items: [a], totalCount: 2 });
  let active = true;
  list.loadSelectedPage = async () => {
    active = false;
    return { items: [{ ...b, revision: "b2" }], totalCount: 1 };
  };
  await list.checkDataChange(() => active);
  assert.equal(list.selection.isRejected([b]), false);
  assert.equal(list.selectedData()[0], b);
});

it("updates unselected rows without replacing an already reviewed off-page selection", async () => {
  const list = page("list");
  list.params = signal({ pi: 1, ps: 2 });
  list.mutation = { pending: () => false };
  const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" };
  await list.setPage(list.params(), { items: [a, b], totalCount: 3 });
  list.selection.check([a, b], [b]);
  const selected = list.selection.rows();
  list.loadPage = async () => ({ items: [{ ...a, revision: "a2" }, { id: "c", revision: "c1" }], totalCount: 3 });
  let checks = 0;
  list.loadSelectedPage = async (_params, ids) => {
    checks++;
    assert.deepEqual([...ids], ["b"]);
    return { items: [{ ...b }], totalCount: 1 };
  };
  await list.checkDataChange();
  assert.equal(list.data()[0].revision, "a2");
  assert.equal(list.selection.rows()[0], selected[0]);
  assert.equal(list.selection.acrossPages(), true);
  assert.equal(checks, 1);
});

it("keeps displayed and exported role names aligned without replacing a rejected version", async () => {
  const list = page("list");
  const { layout } = createListLayout();
  list.params = signal({ pi: 1, ps: 10 });
  let conflicts = 0, exported;
  list.mutation = { pending: () => false, confirmRefresh: async () => { conflicts++; return false; } };
  const user = { id: "u", revision: "v1", roleNames: ["Old"] };
  let items = [user, { id: "other", revision: "v2" }];
  list.loadPage = async () => ({ items: structuredClone(items), totalCount: items.length });
  await list.onRouted(list.params());
  layout.selection.set(list.selection);
  layout.title = signal("Users");
  layout.columns.set([{ index: "roleNames", title: "Roles" }]);
  layout.messages = { error: text => assert.fail(text) };
  layout.xlsx = { export: ({ sheets }) => { exported = sheets[0].data[1][0]; } };
  const render = () => {
    layout.data.set(list.data());
    layout.builtIn.set({ list: layout.tableRows(), _columns: layout.tableColumns() });
    return layout.tableRows();
  };
  const visible = render();
  visible[0].checked = true;
  visible[1].disabled = true;
  const initial = list.data();
  await list.checkDataChange();
  assert.equal(list.data(), initial);
  layout.onChange({ type: "checkbox", checkbox: visible });
  items = [user];
  await list.onRouted(list.params());
  assert.equal(list.selection.removedCount, 1);
  items = [{ ...user, roleNames: ["New"] }];
  await list.checkDataChange();
  assert.equal(render()[0].roleNames[0], "New");
  assert.equal(layout.tableRows()[0].checked, true);
  await layout.exportSelected();
  assert.equal(exported, "New");
  assert.equal(list.selection.removedCount, 1);
  assert.equal(conflicts, 0);
  await list.onRouted(list.params());
  assert.equal(list.selection.removedCount, 0);
  items = [{ ...user, revision: "v3", roleNames: ["Changed"] }];
  await list.checkDataChange();
  assert.equal(conflicts, 1);
  assert.equal(list.selection.rows()[0].revision, "v1");
  assert.equal(list.data()[0].roleNames[0], "New");
});

it("checks selections made during a notification reread against the returned versions", async () => {
  for (const scenario of ["check", "uncheck", "replace", "page", "ids"]) {
    const list = page("list");
    list.params = signal({ pi: 1, ps: 2 });
    list.mutation = { pending: () => false, confirmRefresh: async () => false };
    const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" }, c = { id: "c", revision: "c1" };
    const latest = { items: [{ ...a, revision: "a2" }, b], totalCount: 3 };
    await list.setPage(list.params(), { items: [a, b], totalCount: 3 });
    const extra = scenario === "page" || scenario === "ids";
    if (extra) list.selection.check([c], [c]);
    else if (scenario !== "check") list.selection.check([a, b], [a]);
    const hold = Promise.withResolvers(), started = Promise.withResolvers();
    const delayed = () => { started.resolve(); return hold.promise; };
    list.loadPage = ({ pi }) => extra && pi === 1 ? Promise.resolve(latest) : delayed();
    if (scenario === "ids") list.loadSelectedPage = delayed;
    const notification = list.checkDataChange();
    await started.promise;
    list.selection.check([a, b], scenario === "uncheck" ? [] : scenario === "replace" ? [b] : [a]);
    hold.resolve(extra ? { items: [c], totalCount: scenario === "ids" ? 1 : 3 } : latest);
    await notification;
    const stale = scenario !== "uncheck" && scenario !== "replace";
    assert.equal(list.pageConflict.has(list.data()), stale, scenario);
    assert.equal(list.data()[0].revision, stale ? "a1" : "a2", scenario);
  }
});

for (const byIds of [false, true]) {
  for (const stale of [false, true]) {
    it("reuses notification reads across checkbox changes / " + (byIds ? "IDs" : "pages") + (stale ? " stale" : " unchanged"), async () => {
      const list = page("list");
      const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" }, c = { id: "c", revision: "c1" };
      list.params = signal({ pi: 1, ps: 1 });
      await list.setPage(list.params(), { items: [a], totalCount: 3 });
      list.selection.check([b, c], [b, c]);
      const reads = [];
      let prompts = 0;
      list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
      const read = async (id, totalCount) => {
        if (reads.includes(id)) throw new Error("offline on repeated read " + id);
        reads.push(id);
        if (id === "b") await list.tableChange({ type: "checkbox", checkbox: [a] });
        if (id === "c" && !stale) await list.tableChange({ type: "checkbox", checkbox: [] });
        const row = { a, b, c }[id];
        return { items: [stale && id === "b" ? { ...b, revision: "b2" } : row], totalCount };
      };
      list.loadPage = ({ pi }) => read("abc"[pi - 1], 3);
      if (byIds) list.loadSelectedPage = (_, [id]) => read(id, 1);
      await list.checkDataChange();
      assert.deepEqual(reads, stale ? ["a", "b"] : ["a", "b", "c"]);
      assert.deepEqual([...list.selectedData()], stale ? [b, c, a] : [b, c]);
      assert.equal(prompts, stale ? 1 : 0);
      if (stale) {
        for (const row of [a, b, c]) assert.equal(list.selection.isRejected([row]), true);
        await list.reviewedOperation(list.selectedData(), () => assert.fail("Submitted a stale selection"));
      }
    });
  }
}

it("retains an already observed change when a later page fails after a checkbox click", async () => {
  const list = page("list");
  const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" };
  list.params = signal({ pi: 1, ps: 1 });
  await list.setPage(list.params(), { items: [a], totalCount: 2 });
  list.selection.check([b], [b]);
  list.mutation = { pending: () => false, confirmRefresh: async () => false };
  list.loadPage = async ({ pi }) => {
    if (pi === 1) return { items: [{ ...a, revision: "a2" }], totalCount: 2 };
    list.selection.check([a], [a]);
    throw new Error("offline");
  };
  await list.checkDataChange();
  assert.equal(list.selection.isRejected([a]), true);
  await list.reviewedOperation([a], () => assert.fail("Submitted the displayed stale version"));
});

for (const state of ["selected", "unchecked", "rechecked"]) {
  it("keeps the result of a complete ID batch when a row disappears / " + state, async () => {
    const list = page("list");
    const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" };
    list.params = signal({ pi: 1, ps: 1 });
    await list.setPage(list.params(), { items: [a], totalCount: 2 });
    list.selection.check([a], [a]);
    list.selection.check([b], [b]);
    let prompts = 0;
    const reads = [];
    list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
    list.loadPage = async () => ({ items: [{ id: "c" }], totalCount: 2 });
    list.loadSelectedPage = async (_, [id]) => {
      reads.push(id);
      if (id === "a") {
        if (state !== "selected") list.selection.check([a], []);
        return { items: [], totalCount: 0 };
      }
      if (state === "unchecked") return { items: [b], totalCount: 1 };
      if (state === "rechecked") list.selection.check([a], [a]);
      throw new Error("Later read failed");
    };
    await list.checkDataChange();
    assert.deepEqual(reads, state === "selected" ? ["a"] : ["a", "b"]);
    assert.equal(prompts, state === "unchecked" ? 0 : 1);
    assert.equal(list.selection.isRejected([b]), state !== "unchecked");
    if (state !== "unchecked") await list.reviewedOperation(list.selectedData(), () => assert.fail("Submitted a removed ID"));
  });
}

it("only checks newly missing IDs when a displayed row moves off page during review", async () => {
  const list = page("list");
  const a = { id: "a", revision: "a1" }, b = { id: "b", revision: "b1" }, c = { id: "c", revision: "c1" };
  const other = { id: "d", revision: "d1" };
  list.params = signal({ pi: 1, ps: 2 });
  await list.setPage(list.params(), { items: [a, other], totalCount: 4 });
  list.selection.check([b], [b]);
  list.mutation = { pending: () => false, confirmRefresh: async () => false };
  const reads = [];
  list.loadPage = async () => { reads.push("page"); return { items: [c, other], totalCount: 4 }; };
  list.loadSelectedPage = async (_, ids) => {
    reads.push(...ids);
    if (reads.length === 2) list.selection.check([a], [a]);
    return { items: [ids[0] === "b" ? b : { ...a, revision: "a2" }], totalCount: 1 };
  };
  await list.checkDataChange();
  assert.deepEqual(reads, ["page", "b", "a"]);
  assert.equal(list.selection.isRejected([a]), true);
  assert.equal(list.data()[0], a);
});

it("compares unversioned tenant values without treating ST checkbox state as a server change", async () => {
  const list = page("list");
  const row = { id: "a", name: "Original", isEnabled: true, checked: true };
  list.params = signal({ pi: 1, ps: 1 });
  await list.setPage(list.params(), { items: [row], totalCount: 1 });
  list.selection.check([row], [row]);
  let prompts = 0, enabled = true;
  list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
  list.loadPage = async () => ({ items: [{ id: "a", name: "Original", isEnabled: enabled }], totalCount: 1 });
  await list.checkDataChange();
  assert.equal(prompts, 0);
  enabled = false;
  await list.checkDataChange();
  assert.equal(prompts, 1);
  assert.equal(list.selection.rows()[0].isEnabled, true);
});

it("reviews a missing selected id even when the list has no revision field", async () => {
  const list = page("list");
  const row = { id: "a" };
  list.params = signal({ pi: 1, ps: 10 });
  await list.setPage(list.params(), { items: [row], totalCount: 1 });
  list.selection.check([row], [row]);
  let prompts = 0;
  list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
  list.loadPage = async () => ({ items: [], totalCount: 0 });
  await list.checkDataChange();
  await list.checkDataChange();
  assert.equal(prompts, 1);
  assert.equal(list.pageConflict.has(list.data()), true);
});

it("corrects the last page without discarding a selection whose revision still matches", async () => {
  const list = page("list");
  const row = { id: "11", revision: "v1" };
  list.params = signal({ pi: 2, ps: 10 });
  list.router = { url: "/list?pi=2" };
  list.loadedUrl = list.router.url;
  await list.setPage(list.params(), { items: [row], totalCount: 11 });
  list.selection.check([row], [row]);
  list.mutation = { pending: () => false, confirmRefresh: () => assert.fail() };
  list.loadPage = async () => ({ items: [], totalCount: 10 });
  list.loadSelectedPage = async () => ({ items: [{ ...row }], totalCount: 1 });
  const pages = [];
  list.navigateWithParams = async params => pages.push(params.pi);
  await list.checkDataChange();
  assert.deepEqual(pages, [1]);
  assert.deepEqual([...list.selection.rows()], [row]);
});

it("clean edits and selected lists reread unrelated events without prompting or replacing reviewed rows", async () => {
  const list = page("list");
  const a = { id: "a", revision: "a1" };
  list.params = signal({ pi: 1, ps: 1 });
  await list.setPage(list.params(), { items: [a], totalCount: 1 });
  list.selection.check([a], [a]);
  let prompts = 0;
  list.mutation = { pending: () => false, confirmRefresh: async () => { prompts++; return false; } };
  let latest = a;
  list.loadPage = async () => ({ items: [latest], totalCount: 1 });
  await list.checkDataChange();
  assert.equal(prompts, 0);
  latest = { id: "a", revision: "a2" };
  await list.checkDataChange();
  await list.checkDataChange();
  assert.equal(prompts, 1);
  assert.equal(list.selection.rows()[0].revision, "a1");
  assert.equal(list.data()[0].revision, "a1");
});

it("queues a single active check, invalidates late results and cancels the old dialog on a session change", async () => {
  const doc = new EventTarget();
  const router = { events: new Subject() };
  const NzModalState = { OPEN: 0, CLOSING: 1 };
  let state = NzModalState.OPEN;
  const editor = { getState: () => state, afterClose: new Subject() }, child = { afterClose: new Subject() };
  const dialogs = { openModals: [editor], afterAllClose: new Subject() };
  const timers = new Set();
  const flush = async () => {
    assert.equal(timers.size, 1);
    const [fn] = timers;
    timers.delete(fn);
    await fn();
  };
  const { GeexDataChanges } = load("../../data-changes.ts", {
    Subject, Injectable: () => type => type, NavigationEnd, Router: router, NzModalService: dialogs, NzModalState, inject: token => token,
  }, { document: doc, setTimeout: fn => { timers.add(fn); return fn; }, clearTimeout: fn => timers.delete(fn) });
  const changes = new GeexDataChanges();
  let active = false, busy = true, checked = 0, cancelled = 0, current;
  const stop = changes.watch({ onDestroy: () => () => {} }, {
    modal: editor, types: ["TodoItem"], active: () => active, busy: () => busy,
    check: async valid => { checked++; current = valid; },
  });
  changes.notify("Other", "other");
  changes.notify("TodoItem", "first");
  changes.notify("TodoItem", "first");
  assert.equal(timers.size, 0);
  active = true;
  router.events.next(new NavigationEnd(1, "/", "/"));
  await flush();
  busy = false;
  dialogs.openModals.push(child);
  await flush();
  assert.equal(checked, 0);
  dialogs.openModals.pop();
  child.afterClose.next();
  child.afterClose.complete();
  changes.notify("TodoItem", "first");
  await flush();
  assert.equal(checked, 1);
  changes.notify("TodoItem", "first");
  assert.equal(timers.size, 0);
  const finish = changes.beginReview(() => cancelled++);
  assert.equal(changes.beginReview(() => cancelled++), undefined);
  assert.equal(current(), true);
  changes.reset();
  assert.equal(current(), false);
  assert.equal(cancelled, 1);
  assert.equal(finish(), false);
  const next = changes.beginReview(() => cancelled++);
  assert.equal(next(), true);
  changes.notify();
  await flush();
  assert.equal(checked, 2);

  // A save can notify before the closing animation removes the editor from openModals.
  assert.equal(current(), true);
  changes.notify("TodoItem", "saved");
  state = NzModalState.CLOSING;
  await flush();
  assert.equal(checked, 2);
  assert.equal(current(), false);
  stop();
  changes.notify();
  assert.equal(timers.size, 0);
});
