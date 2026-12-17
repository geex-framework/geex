import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import ts from "typescript";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("GeexHttpInterceptor", () => {
  it("ships default zh-CN status messages and login path tokens", () => {
    const tokens = fs.readFileSync(path.join(__dirname, "tokens.ts"), "utf8");
    assert.match(tokens, /GEEX_DEFAULT_HTTP_STATUS_MESSAGES/);
    assert.match(tokens, /GEEX_HTTP_STATUS_MESSAGES/);
    assert.match(tokens, /GEEX_LOGIN_PATH/);
    assert.match(tokens, /\/authentication\/login/);
    assert.match(tokens, /GEEX_AFTER_LOGIN_NAVIGATE/);
    assert.match(tokens, /window\.clearHistory/);
    assert.match(tokens, /clear-history\.extension/);
    assert.match(tokens, /SILENT_REQUEST/);
  });

  it("shows a new 401 login confirm after the previous modal closes", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-http.interceptor.ts"), "utf8");
    assert.match(source, /exhaustMap/);
    assert.match(source, /debounceTime\(100\)/);
    assert.doesNotMatch(source, /distinctUntilChanged/);
    assert.doesNotMatch(source, /switchMap/);
  });

  it("shows validation details for HTTP 400 and preserves fallbacks and silent requests", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-http.interceptor.ts"), "utf8");
    const { outputText } = ts.transpileModule(source, {
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true },
    });
    class HttpErrorResponse {}
    const exports = {};
    vm.runInNewContext(outputText, { exports, require: () => ({ HttpErrorResponse, Injectable: () => () => {} }) });
    const displayed = [];
    const handler = Object.assign(Object.create(exports.GeexHttpInterceptor.prototype), {
      statusMessages: { 400: "Bad request", 500: "Server error" },
      notifyHttpError: (status, message) => displayed.push([status, message]),
    });
    const report = (status, extensions, silent = false) => {
      const error = { message: "Duplicate code", extensions };
      handler.checkStatus(Object.assign(new HttpErrorResponse(), { status, error: { errors: [error] } }), silent);
    };

    report(400, { code: "VALIDATION_ERROR" });
    report(400, { code: "VALIDATION_ERROR" }, true);
    report(400, { code: "GRAPHQL_VALIDATION_FAILED" });
    report(400, { code: "VALIDATION_ERROR", message: "Host detail" });
    report(409, {});
    report(500, { code: "VALIDATION_ERROR" });
    assert.deepEqual(displayed, [
      [400, "Duplicate code"], [400, "Bad request"], [400, "Host detail"], [409, "Duplicate code"], [500, "Server error"],
    ]);
  });

  it("exposes override hooks on the interceptor", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-http.interceptor.ts"), "utf8");
    for (const hook of [
      "notifyHttpError",
      "onUnauthorized",
      "handleHttpStatus",
      "shouldAttachTenant",
      "buildLoginConfirmOptions",
      "handleGraphQLErrors",
      "handleGraphQLNetworkError",
      "buildCommonHeaders",
    ]) {
      assert.match(source, new RegExp(hook));
    }
  });

  it("re-exports http surface from package entry", () => {
    const api = fs.readFileSync(path.join(__dirname, "..", "public-api.ts"), "utf8");
    assert.match(api, /export \* from "\.\/http"/);
  });
});
