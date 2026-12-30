import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { join } from "node:path";
import { test } from "node:test";
import { compileFunction } from "node:vm";
import ts from "typescript";

const source = readFileSync(new URL("./array.extension.ts", import.meta.url), "utf8");
const js = ts.transpileModule(source, {
  compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
}).outputText;
compileFunction(js, ["exports", "require"])({}, createRequire(import.meta.url));

test("array queries preserve the element, missing and fallback types under strict TypeScript", () => {
  const options = {
    strict: true, noEmit: true, types: [], target: ts.ScriptTarget.ES2022,
    module: ts.ModuleKind.ESNext, moduleResolution: ts.ModuleResolutionKind.Bundler,
  };
  const host = ts.createCompilerHost(options);
  const program = ts.createProgram([join(import.meta.dirname, "array.extension.spec.ts")], options, host);
  const errors = ts.getPreEmitDiagnostics(program);
  assert.equal(errors.length, 0, ts.formatDiagnostics(errors, host));
});

test("average returns a number and counts all entries including zero", () => {
  assert.equal([0, 5, -2].average(), 1);
});

test("average projects each value once and counts zero projections", () => {
  const rows = [{ qty: 0 }, { qty: 10 }];
  const visited = [];
  assert.equal(rows.average(row => { visited.push(row); return row.qty; }), 5);
  assert.deepEqual(visited, rows);
});

test("clear empties the original array even when it contains falsy values", () => {
  for (const value of [0, false, "", null, undefined]) {
    const rows = ["left", value, "right"];
    rows.clear();
    assert.deepEqual(rows, []);
  }
});

test("firstOrDefault distinguishes a single fallback from a predicate", () => {
  for (const fallback of [0, false, "", null, { code: "HQ" }]) {
    assert.equal([].firstOrDefault(fallback), fallback);
    assert.equal([0].firstOrDefault(fallback), 0);
  }
  assert.equal([0, 3].firstOrDefault(item => item > 0), 3);
  assert.equal([0, 3].firstOrDefault(item => item < 0, -1), -1);
  assert.equal([].firstOrDefault(undefined, "empty"), "empty");
});

test("default queries distinguish no match, falsy matches and non-unique matches", () => {
  for (const query of ["firstOrDefault", "lastOrDefault", "singleOrDefault"]) {
    assert.equal([][query](), undefined);
    assert.equal([][query](0), 0);
    assert.equal([][query](undefined, "default"), "default");
    assert.equal([1][query](item => item === 2), undefined);
    assert.equal([1][query](item => item === 2, null), null);
    assert.equal([false][query](true), false);
  }
  assert.equal([1, 2].lastOrDefault(), 2);
  assert.throws(() => [1, 2].singleOrDefault());
});

test("sequence comparisons include all positions used to detect permission changes", () => {
  assert.equal(["Read", "Write"].sequenceEqual(["Read", "Write"]), true);
  assert.equal(["Read", "Write"].sequenceEqual(["Write", "Read"]), false);
  assert.equal(["Read"].sequenceEqual([]), false);
  assert.equal(new Array(1).sequenceEqual(["Read"]), false);
});

test("thenBy keeps descending primary order and breaks only ties", () => {
  const rows = ["A2", "B1", "B2", "A1"];
  assert.deepEqual(rows.orderByDescending(row => row[0]).thenBy(row => row[1]), ["B1", "B2", "A1", "A2"]);
});

test("sorting leaves the input and other branches intact and orderBy starts a new order", () => {
  const rows = ["B2", "A1", "B1", "A2", "X3"];
  const selected = rows.where(row => row !== "X3");
  const grouped = selected.orderBy(row => row[0]);
  const ascending = grouped.thenBy(row => row[1]);
  const descending = grouped.thenByDescending(row => row[1]);
  assert.deepEqual(selected, ["B2", "A1", "B1", "A2"]);
  assert.deepEqual(grouped, ["A1", "A2", "B2", "B1"]);
  assert.deepEqual(ascending, ["A1", "A2", "B1", "B2"]);
  assert.deepEqual(descending, ["A2", "A1", "B2", "B1"]);
  assert.deepEqual(grouped.orderBy(row => row[1]).thenByDescending(row => row[0]), ["B1", "A1", "B2", "A2"]);
});

test("thenByDescending retains multiple prior rules including a custom comparer", () => {
  const rows = ["b11", "A12", "a11", "B21", "a22", "A21"];
  const sorted = rows
    .orderBy(row => row[0], (left, right) => left[0].toLowerCase().localeCompare(right[0].toLowerCase()))
    .thenBy(row => row[1])
    .thenByDescending(row => row[2]);
  assert.deepEqual(sorted, ["A12", "a11", "a22", "A21", "b11", "B21"]);
});

test("array adapters accept array projections and the declared list operands", () => {
  const { List } = createRequire(import.meta.url)("linqts-camelcase");
  const keys = ["A", "B"];
  const rows = new List([{ code: "A", qty: 3 }, { code: "A", qty: 4 }]);
  const key = code => code;
  const byCode = row => row.code;
  assert.deepEqual(keys.groupJoin(rows, key, byCode, (_, items) => items.count()), [2, 0]);
  assert.deepEqual(keys.linqJoin(rows, key, byCode, (_, row) => row.qty), [3, 4]);
  assert.deepEqual(keys.selectMany(code => [code, code]), ["A", "A", "B", "B"]);
  assert.deepEqual(keys.except(["B"]), ["A"]);
  assert.deepEqual(keys.union(["B", "C"]), ["A", "B", "C"]);
  assert.deepEqual(keys.zip([1], (code, rank) => code + rank), ["A1"]);
});
