import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import vm from "node:vm";
import ts from "typescript";
import { Injector, runInInjectionContext, signal } from "@angular/core";
import { toSignal } from "@angular/core/rxjs-interop";
import * as rxjs from "rxjs";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("Geex module contributions", () => {
  it("composes multi-provider modules before overrides and init", () => {
    const contribution = fs.readFileSync(path.join(__dirname, "module-contribution.ts"), "utf8");
    const geex = fs.readFileSync(path.join(__dirname, "geex.ts"), "utf8");
    assert.match(contribution, /GEEX_MODULE_CONTRIBUTIONS/);
    assert.match(contribution, /multi:\s*true/);
    assert.match(contribution, /makeEnvironmentProviders/);
    assert.match(geex, /contribution\.createModules/);
    assert.match(geex, /Object\.assign\(modules, overrides\)/);
    assert.match(geex, /Geex module.*already registered/);
  });
});

it("uses the initial viewport before the first resize and observes later rotations", async t => {
  const window = Object.assign(new EventTarget(), { innerWidth: 390, innerHeight: 844 });
  const load = (name, imports) => {
    const source = fs.readFileSync(path.join(__dirname, name), "utf8");
    const { outputText } = ts.transpileModule(source, {
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
    });
    const exports = {};
    vm.runInNewContext(outputText, { exports, window, require: id => imports[id] });
    return exports;
  };
  const { createUiModule } = load("modules.ts", {
    "@angular/core": { signal }, "@angular/core/rxjs-interop": { toSignal },
    rxjs, "rxjs/operators": rxjs, "./guarded-signal": load("guarded-signal.ts", {}),
  });
  const injector = Injector.create({ providers: [] });
  t.after(() => injector.destroy());
  const create = () => runInInjectionContext(injector, () => createUiModule(injector));
  const ui = create();
  await ui.init();
  assert.equal(ui.isMobile(), true);
  Object.assign(window, { innerWidth: 844, innerHeight: 390 });
  const desktop = create();
  await desktop.init();
  assert.equal(desktop.isMobile(), false);
  window.dispatchEvent(new Event("resize"));
  await new Promise(resolve => setTimeout(resolve, 250));
  assert.equal(ui.isMobile(), false);
});
