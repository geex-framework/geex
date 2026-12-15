import { describe, it } from "node:test";
import assert from "node:assert/strict";
import ts from "typescript";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("geex-i18n cycle guard", () => {
  it("translate loader does not inject GEEX_I18N", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-translate-loader.ts"), "utf8");
    assert.doesNotMatch(source, /inject\(GEEX_I18N[,)]/);
    assert.match(source, /GEEX_I18N_PACKS/);
  });

  it("GEEX_I18N provider does not depend on GeexI18nService", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-i18n.ts"), "utf8");
    assert.match(source, /provide: GEEX_I18N, useValue: I18N/);
    assert.doesNotMatch(source, /deps:\s*\[GeexI18nService\]/);
  });
});

describe("framework translation packs", () => {
  it("provides the same keys and named placeholders in both languages", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-i18n-packs.ts"), "utf8");
    const { outputText } = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS } });
    const exports = {};
    new Function("exports", outputText)(exports);
    function shape(value) {
      if (typeof value === "string") {
        assert.ok(value.trim());
        return value.match(/\{\w+\}/g)?.sort() ?? [];
      }
      return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, shape(item)]));
    }
    assert.deepEqual(shape(exports.geexI18nPacks["en-us"]), shape(exports.geexI18nPacks["zh-cn"]));
  });
});
