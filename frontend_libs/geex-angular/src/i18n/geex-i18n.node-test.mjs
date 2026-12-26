import { describe, it } from "node:test";
import assert from "node:assert/strict";
import ts from "typescript";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { merge } from "lodash-es";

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
  it("preserves a business key named get across language pack merges and still resolves dynamic keys elsewhere", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-i18n.service.ts"), "utf8");
    const { outputText } = ts.transpileModule(source, { compilerOptions: {
      target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true,
    } });
    const exports = {};
    const runtime = {
      Injectable: () => type => type, merge,
      default: { init: (lang, packs) => packs[lang] }, currentDictionary: { set() {} },
    };
    new Function("exports", "require", outputText)(exports, () => runtime);
    const service = { kiwiLangs: {}, currentLang: "zh-cn" };
    const update = translations => exports.GeexI18nService.prototype.merge.call(service, translations);
    const pack = { "zh-cn": { Policies: { fields: { get: "允许 GET" } } }, "en-us": { Policies: { fields: { get: "Get" } } } };
    update(pack);
    update({ "zh-cn": { Policies: { title: "策略" } } });
    const labels = service.kiwiLangs["zh-cn"].Policies;
    assert.equal(labels.fields.get, "允许 GET");
    assert.equal(service.kiwiLangs["en-us"].Policies.fields.get, "Get");
    assert.equal(labels.get("title"), "策略");
    assert.equal(labels.get("missing"), "I18N.Policies.missing");
    assert.equal(labels.get("missing", "fallback"), "fallback");
    update({ "zh-cn": { Policies: { get: "读取" } } });
    assert.equal(service.kiwiLangs["zh-cn"].Policies.get, "读取");
    assert.equal(service.kiwiLangs["zh-cn"].Policies.fields.get, "允许 GET");
  });

  it("publishes the selected dictionary before Delon revalidates mounted controls", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-i18n.service.ts"), "utf8");
    const { outputText } = ts.transpileModule(source, { compilerOptions: {
      target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true,
    } });
    const exports = {};
    let current;
    const runtime = {
      Injectable: () => type => type, registerLocaleData() {},
      default: { init: lang => lang }, currentDictionary: { set: lang => { current = lang; } },
    };
    new Function("exports", "require", outputText)(exports, () => runtime);
    const observed = [];
    const service = {
      nzI18nService: { setLocale() {}, setDateLocale() {} },
      delonLocaleService: { setLocale: () => observed.push(current) },
    };
    for (const lang of ["en-us", "zh-cn"]) {
      exports.GeexI18nService.prototype.updateLangData.call(service, lang);
    }
    assert.deepEqual(observed, ["en-us", "zh-cn"]);
  });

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
