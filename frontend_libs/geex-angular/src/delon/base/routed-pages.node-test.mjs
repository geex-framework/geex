import assert from "node:assert/strict";
import fs from "node:fs";
import { it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import { signal, computed } from "@angular/core";
import { cloneDeep, isEqual } from "lodash-es";

function page(kind, invalidation) {
  const source = fs.readFileSync(new URL(`./routed-${kind}.component.base.ts`, import.meta.url), "utf8");
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true },
  });
  const exports = {};
  const stubs = {
    RoutedComponent: class {}, signal, computed, cloneDeep, isEqual,
    Component: () => type => type, takeUntilDestroyed: () => {},
    ListInvalidation: "list", GeexTabPolicy: "policy",
    inject: token => token === "list" ? invalidation ?? { saved: { pipe: () => ({ subscribe() {} }) } }
      : token === "policy" ? { key: url => url.split("?")[0] } : {},
  };
  vm.runInNewContext(outputText, { exports, require: () => stubs });
  const Page = exports.RoutedListComponent ?? exports.RoutedEditComponent;
  const instance = new Page();
  if (instance.draft) {
    const root = { firstChild: instance.draft.route };
    instance.draft.router = { routerState: { root }, currentNavigation: () => null };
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

function editorWithForm() {
  const editor = page("edit");
  const form = { value: { lines: [{ qty: 1 }] }, marked: 0, markAsPristine() { this.marked++; } };
  editor.bindForm(form);
  form.value.lines[0].qty = 2;
  return { editor, draft: editor.draft, form };
}

it("prompts once and retains nested edits until the router actually leaves", async () => {
  const { draft, form } = editorWithForm();
  let prompts = 0;
  draft.modal = { confirm: dialog => { prompts++; dialog.nzOnCancel(); } };
  assert.deepEqual(await Promise.all([draft.canLeave(), draft.canLeave()]), [false, false]);
  assert.equal(prompts, 1);
  draft.modal = { confirm: dialog => dialog.nzOnOk() };
  assert.equal(await draft.canLeave(), true);
  assert.equal(form.value.lines[0].qty, 2);
  assert.equal(draft.original.lines[0].qty, 1);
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
  assert.equal(await draft.canLeave(), false);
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
