import assert from "node:assert/strict";
import fs from "node:fs";
import { it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import { signal, computed } from "@angular/core";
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

function page(kind, invalidation, dictionary = geexI18nPacks["zh-cn"]) {
  const exports = load(`./routed-${kind}.component.base.ts`, {
    RoutedComponent: class {}, signal, computed, cloneDeep, escape, isEqual,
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

it("keeps the latest page, ignores a late response and clears selections only for a new result", () => {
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
  assert.equal(list.selectedData().length, 0);
  list.onAllChecked(true);
  list.setPage(first, { items: [] });
  assert.equal(list.total(), 23);
  assert.equal(list.data()[0].id, "c");
  assert.equal(list.selectedData()[0].id, "c");
  list.setPage(next, { items: [null, { id: "current" }] });
  assert.equal(list.total(), 1);
  list.setPage(next, { totalCount: 0 });
  assert.equal(list.data().length, 0);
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
