import assert from "node:assert/strict";
import fs from "node:fs";
import { it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import { signal, computed, ViewEncapsulation } from "@angular/core";
import { cloneDeep, escape, isEqual } from "lodash-es";

function load(file, stubs) {
  const source = fs.readFileSync(new URL(file, import.meta.url), "utf8");
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true },
  });
  const exports = {};
  vm.runInNewContext(outputText, { exports, require: () => stubs });
  return exports;
}

const { geexI18nPacks } = load("../../i18n/geex-i18n-packs.ts");

const { GeexListSelection } = load("./list-selection.ts", { signal, computed, isEqual });

function page(kind, invalidation, dictionary = geexI18nPacks["zh-cn"]) {
  const { confirmDiscard } = load("./form-modal.ts", { escape });
  const exports = load(`./routed-${kind}.component.base.ts`, {
    RoutedComponent: class {}, GeexListSelection, signal, computed, cloneDeep, confirmDiscard, isEqual,
    Component: () => type => type, takeUntilDestroyed: () => {},
    ListInvalidation: "list", GeexTabPolicy: "policy", GEEX_I18N: "dictionary",
    inject: token => token === "dictionary" ? dictionary
      : token === "list" ? invalidation ?? { saved: { pipe: () => ({ subscribe() {} }) } }
      : token === "policy" ? { key: url => url.split("?")[0] } : {},
  });
  const Page = exports.RoutedListComponent ?? exports.RoutedEditComponent;
  const instance = new Page();
  if (instance.draft) {
    const root = { firstChild: instance.draft.route };
    instance.draft.router = { routerState: { root }, currentNavigation: () => null };
    instance.draft.reuse = { get: () => ({ title: { text: "新建任务" } }) };
    instance.closed = [];
    instance.draft.tabs = { closeCurrent: options => instance.closed.push(options) };
  }
  return instance;
}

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

it("returns to the last available page when the current page disappears", async () => {
  const list = page("list");
  list.router = { url: "/list?pi=3" };
  list.loadedUrl = list.router.url;
  const params = { pi: 3, ps: 10, name: "a" };
  list.params = signal(params);
  const requests = [];
  let pi;
  list.paramsForm = { get: key => key === "pi" && { setValue: value => { pi = value; } } };
  list.refresh = () => requests.push(pi);
  list.loadPage = async () => ({ items: [], totalCount: 19 });
  await list.onRouted(params);
  list.loadPage = async () => ({ items: [], totalCount: 0 });
  await list.onRouted(params);
  list.params.set({ ...params, pi: 1 });
  await list.onRouted(list.params());
  assert.deepEqual(requests, [2, 1]);
});

it("defers page correction until the originating list is active again", async () => {
  const list = page("list");
  const params = { pi: 3, ps: 10 };
  list.params = signal(params);
  list.router = { url: "/list?pi=3" };
  list.loadedUrl = list.router.url;
  list.loadPage = async () => ({ items: [], totalCount: 11 });
  list.refresh = () => assert.fail("a cached list cannot take focus");
  const response = list.onRouted(params);
  list.router.url = "/other";
  await response;
  assert.equal(list.loadedUrl, undefined);
});

it("prunes vanished records only when the complete result is visible", () => {
  const list = page("list");
  const params = { pi: 1, ps: 2 };
  list.params = signal(params);
  list.setPage(params, { items: [{ id: "1" }, { id: "2" }], totalCount: 3 });
  list.onAllChecked(true);
  list.setPage(params, { items: [{ id: "1", name: "new" }], totalCount: 3 });
  assert.equal(list.selectedData().length, 2);
  assert.equal(list.selectedData()[0].name, "new");
  list.setPage(params, { items: [{ id: "1" }], totalCount: 1 });
  assert.equal(list.selectedData().length, 1);
  assert.equal(list.selection.acrossPages(), false);
  list.setPage(params, { items: [], totalCount: 0 });
  assert.equal(list.selectedData().length, 0);
});

it("resets pagination for a search or page size change, preserving the filter on refresh", async () => {
  const list = page("list");
  const value = { pi: 6, ps: 10, name: "Supplier" };
  const requests = [];
  list.paramsForm = {
    value, get: key => ({ setValue: v => value[key] = v }),
    patchValue: patch => Object.assign(value, patch),
  };
  list.refresh = () => requests.push({ ...value });
  list.search();
  await list.tableChange({ type: "pi", pi: 4, ps: 10 });
  await list.tableChange({ type: "ps", pi: 4, ps: 25 });
  assert.deepEqual(requests.map(r => [r.pi, r.ps, r.name]), [[1,10,"Supplier"], [4,10,"Supplier"], [1,25,"Supplier"]]);
});

function editorWithForm(dictionary) {
  const editor = page("edit", undefined, dictionary);
  const form = { value: { lines: [{ qty: 1 }] }, marked: 0, markAsPristine() { this.marked++; } };
  editor.bindForm(form);
  form.value.lines[0].qty = 2;
  return { editor, draft: editor.draft, form };
}

function tabWorkspace() {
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
    Router: router, ReuseTabService: reuse, GeexTabPolicy: { key: url => url }, inject: token => token,
  });
  function add(url, allow, dirty = true) {
    const draft = { dirty, pending: () => false, canLeave: () => {
      assert.equal(router.url, url);
      return allow;
    } };
    items.push({ url, closable: true, _handle: { componentRef: { instance: { draft } } } });
    return draft;
  }
  return { tabs: new GeexTabService(), router, visits, origin, add, reuse };
}

it("closes a clean tab in place and returns from a confirmed draft to the exact initiating URL", async () => {
  const { tabs, visits, origin, add, reuse } = tabWorkspace();
  add("/clean", false, false);
  add("/edit", true);
  assert.equal(await tabs.close("/clean"), true);
  assert.deepEqual(visits, []);
  assert.equal(await tabs.close("/edit"), true);
  assert.deepEqual(visits, ["/edit", origin]);
  assert.equal(reuse.get("/edit"), undefined);
});

it("stops bulk close on the first cancellation and keeps the remaining drafts", async () => {
  const { tabs, router, origin, add, reuse } = tabWorkspace();
  add("/a", true);
  add("/b", false);
  add("/c", true);
  assert.equal(await tabs.closeOthers(origin, true), false);
  assert.equal(router.url, "/b");
  assert.deepEqual(reuse.items.map(item => item.url), [origin, "/b", "/c"]);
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

it("retains a draft if either navigation fails or a different editor takes its place", async () => {
  const { tabs, router, origin, add, reuse } = tabWorkspace();
  const draft = add("/edit", true);
  router.blocked = "/edit";
  draft.canLeave = () => assert.fail("must activate before prompting");
  assert.equal(await tabs.close("/edit"), false);
  router.blocked = origin;
  draft.canLeave = () => true;
  assert.equal(await tabs.close("/edit"), false);
  assert.ok(reuse.get("/edit"));
  router.blocked = undefined;
  router.url = origin;
  draft.canLeave = () => { reuse.get("/edit")._handle = null; return true; };
  assert.equal(await tabs.close("/edit"), false);
  assert.ok(reuse.get("/edit"));
});

it("prompts once and retains nested edits until the router actually leaves", async () => {
  const { draft, form } = editorWithForm();
  let prompts = 0;
  draft.modal = { confirm: dialog => {
    prompts++;
    assert.equal(dialog.nzTitle, "新建任务有尚未保存的更改");
    assert.equal(dialog.nzContent, "放弃更改后, 已填写的内容将丢失.");
    assert.equal(dialog.nzCancelText, "继续编辑");
    assert.equal(dialog.nzOkText, "放弃更改");
    assert.equal(dialog.nzAutofocus, "cancel");
    assert.equal(dialog.nzCentered, true);
    assert.equal(dialog.nzOkDanger, true);
    dialog.nzOnCancel();
  } };
  assert.deepEqual(await Promise.all([draft.canLeave(), draft.canLeave()]), [false, false]);
  assert.equal(prompts, 1);
  draft.modal = { confirm: dialog => dialog.nzOnOk() };
  assert.equal(await draft.canLeave(), true);
  assert.equal(form.value.lines[0].qty, 2);
  assert.equal(draft.original.lines[0].qty, 1);
});

it("can prompt a standalone draft without a tab provider", async () => {
  const { draft } = editorWithForm();
  draft.reuse = null;
  draft.modal = { confirm: dialog => {
    assert.equal(dialog.nzTitle, "当前页面有尚未保存的更改");
    dialog.nzOnCancel();
  } };
  assert.equal(await draft.canLeave(), false);
});

it("reads the current dictionary again when reopening the same draft confirmation", async () => {
  let pack = geexI18nPacks["zh-cn"];
  const { draft } = editorWithForm({ get Geex() { return pack.Geex; } });
  draft.reuse = null;
  const dialogs = [];
  draft.modal = { confirm: dialog => { dialogs.push(dialog); dialog.nzOnCancel(); } };
  await draft.canLeave();
  pack = geexI18nPacks["en-us"];
  await draft.canLeave();
  assert.equal(dialogs[0].nzTitle, "当前页面有尚未保存的更改");
  assert.equal(dialogs[1].nzTitle, "This page has unsaved changes");
  assert.equal(dialogs[1].nzContent, "Discarding these changes will erase your input.");
  assert.equal(dialogs[1].nzCancelText, "Keep editing");
  assert.equal(dialogs[1].nzOkText, "Discard changes");
});

it("keeps tab names literal when the host moves the page placeholder", async () => {
  const labels = { ...geexI18nPacks["en-us"].Geex.editDraft, unsavedTitle: "Unsaved changes in {page}" };
  const { draft } = editorWithForm({ Geex: { editDraft: labels } });
  draft.reuse = { get: () => ({ title: { text: "<Plan> $&" } }) };
  draft.modal = { confirm: dialog => {
    assert.equal(dialog.nzTitle, "Unsaved changes in &lt;Plan&gt; $&amp;");
    dialog.nzOnCancel();
  } };
  assert.equal(await draft.canLeave(), false);
});

it("reads the host's pending message while a save is running", async () => {
  const { draft } = editorWithForm({ Geex: { editDraft: { saving: "同步中" } } });
  const messages = [];
  draft.message = { info: text => messages.push(text) };
  const done = Promise.withResolvers();
  const request = draft.save(() => done.promise, "/list");
  assert.equal(await draft.canLeave(), false);
  done.resolve(false);
  await request;
  assert.deepEqual(messages, ["同步中"]);
});

it("commits only the submitted snapshot and keeps changes made during a pending save", async () => {
  const { editor, draft, form } = editorWithForm();
  const done = Promise.withResolvers();
  const request = draft.save(async (value, original) => {
    assert.equal(original.lines[0].qty, 1);
    await done.promise;
    assert.equal(value.lines[0].qty, 2);
    return true;
  }, "/list");
  form.value.lines[0].qty++;
  const messages = [];
  draft.message = { info: text => messages.push(text) };
  assert.equal(await draft.canLeave(), false);
  assert.deepEqual(messages, ["正在保存, 请稍候."]);
  await draft.save(() => assert.fail("double submission"), "/list");
  done.resolve();
  await request;
  assert.equal(draft.original.lines[0].qty, 2);
  assert.equal(draft.dirty, true);
  assert.equal(form.marked, 1);
  assert.equal(editor.closed.length, 0);
  await draft.save(async () => false, "/list");
  assert.equal(draft.dirty, true);
  await draft.save(async () => true, "/list");
  assert.equal(editor.closed[0].fallbackUrl, "/list");
  assert.equal(editor.closed[0].refreshOrigin, true);
  assert.equal(draft.dirty, false);
});

it("never closes a sibling tab or marks a rebound form pristine", async () => {
  const { editor, draft } = editorWithForm();
  draft.router.routerState.root.firstChild = {};
  await draft.save(async () => true, "/list");
  assert.equal(editor.closed.length, 0);
  assert.equal(draft.dirty, false);
  draft.router.routerState.root.firstChild = draft.route;
  const request = draft.save(async () => true, "/list");
  draft.bind(() => ({ name: "new" }));
  await request;
  assert.equal(draft.original.name, "new");
  assert.equal(editor.closed.length, 0);
});

it("refreshes just the originating list after a confirmed background save, even with newer edits", async () => {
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
  const { draft, form } = editorWithForm();
  draft.lists = lists;
  await draft.save(async () => false, "/list");
  assert.deepEqual(affected, []);
  await draft.save(async () => {
    lists.originKey = "/other";
    form.value.lines[0].qty++;
    return true;
  }, "/list");
  assert.deepEqual(affected, ["/list"]);
  assert.equal(draft.dirty, true);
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

it("keeps the theme's info alert colors for the list toolbar regardless of selection", () => {
  const read = ext => fs.readFileSync(new URL(`../layout/list-page-layout.component.${ext}`, import.meta.url), "utf8");
  assert.match(read("ts"), /<nz-alert\b[^>]*class="toolbar"[^>]*nzType="info"/);
  for (const [, rules] of read("css").matchAll(/\.toolbar\b[^{]*\{([^}]*)\}/g)) {
    assert.doesNotMatch(rules, /\b(?:color|background(?:-color)?|border(?:-color)?)\s*:/);
  }
});

function createListLayout() {
  const input = value => signal(value);
  input.required = () => signal(undefined);
  const labels = { ...geexI18nPacks["zh-cn"] };
  const { ListPageLayoutComponent } = load("../layout/list-page-layout.component.ts", {
    GeexListSelection, contentChild: () => signal(undefined), GeexPageLayout: class {}, Component: () => type => type, ViewEncapsulation, viewChild: () => signal(undefined), computed, input, output: () => ({}), inject: () => labels,
  });
  return { layout: new ListPageLayoutComponent(), labels };
}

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

it("keeps headers centered when ST shares its text alignment classes across headers and cells", () => {
  const css = fs.readFileSync(new URL("../layout/list-page-layout.component.css", import.meta.url), "utf8");
  assert.match(css, /list-page-layout \.ant-table-thead > tr > th\s*\{[^}]*text-align:\s*center\s*!important/);
});

it("centers selection, status and action cells while preserving ST defaults and explicit classes", () => {
  const { layout } = createListLayout();
  const columns = [
    { type: "checkbox", fixed: "left" }, { type: "radio" }, { type: "yn" },
    { type: "badge" }, { type: "tag" }, { type: "enum" }, { buttons: [{ text: "View" }] },
    { type: "number" }, { type: "currency" }, { type: "date" },
    { index: "id" }, { index: "name" }, { index: "description" },
    { type: "yn", className: ["text-left", "custom"] },
  ].map(column => Object.freeze(column));
  layout.columns.set(columns);
  const result = layout.tableColumns();
  assert.equal(result.length, columns.length);
  assert.equal(result[0].fixed, "left");
  for (const column of result.slice(0, 7)) assert.equal(column.className, "text-center");
  for (const column of result.slice(7, -1)) assert.equal(column.className, undefined);
  assert.equal(result.at(-1).className, columns.at(-1).className);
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
