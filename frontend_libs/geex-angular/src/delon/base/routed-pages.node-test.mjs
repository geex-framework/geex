import assert from "node:assert/strict";
import fs from "node:fs";
import { it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import { signal, computed } from "@angular/core";
import { cloneDeep, isEqual } from "lodash-es";

function page(kind) {
  const source = fs.readFileSync(new URL(`./routed-${kind}.component.base.ts`, import.meta.url), "utf8");
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true },
  });
  const exports = {};
  const stubs = {
    RoutedComponent: class {}, signal, computed, cloneDeep, isEqual,
    Component: () => type => type, inject: () => ({}),
  };
  vm.runInNewContext(outputText, { exports, require: () => stubs });
  const Page = exports.RoutedListComponent ?? exports.RoutedEditComponent;
  return new Page();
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

it("retains nested edits on cancel and restores an independent baseline on discard", async () => {
  const editor = page("edit");
  const form = { value: { lines: [{ qty: 1 }] }, reset(v) { this.value = v; }, markAsPristine() {} };
  editor.bindForm(form);
  assert.equal(await editor.closableCheck(), true);
  form.value.lines[0].qty = 2;
  editor.nzModalSrv = { confirm: dialog => dialog.nzOnCancel() };
  assert.equal(await editor.closableCheck(), false);
  assert.equal(form.value.lines[0].qty, 2);
  editor.nzModalSrv = { confirm: dialog => dialog.nzOnOk() };
  assert.equal(await editor.closableCheck(), true);
  assert.equal(form.value.lines[0].qty, 1);
  form.value.lines[0].qty = 3;
  assert.equal(editor.isEntityDirty(), true);
});
