import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import ts from "typescript";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { firstValueFrom, throwError } from "rxjs";

import { withTenantQuery } from "./tenant-query.ts";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

function loadInterceptor(HttpErrorResponse = class {}, geex, bindings = {}) {
  const source = fs.readFileSync(path.join(__dirname, "geex-http.interceptor.ts"), "utf8");
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true },
  });
  const exports = {};
  vm.runInNewContext(outputText, { exports, URL, URLSearchParams, require: () => ({
    geex, withTenantQuery, HttpErrorResponse, HttpContext: class {}, Injectable: () => () => {},
    mergeMap() {}, catchError() {}, finalize() {}, ...bindings,
  }) });
  return exports;
}

describe("GeexHttpInterceptor", () => {
  it("preserves this tab's host selection and respects explicit request tenants", async () => {
    await import("@angular/compiler");
    const { HttpRequest } = await import("@angular/common/http");
    let selection = { status: "host", code: "" };
    const { GeexHttpInterceptor } = loadInterceptor(undefined, { multiTenant: { selection: () => selection } });
    const handler = Object.create(GeexHttpInterceptor.prototype);
    const send = request => handler.intercept(request, { handle: value => ({ pipe: () => value }) });
    const current = new HttpRequest("GET", "/graphql");
    const host = send(current);
    assert.equal(host.headers.get("__tenant"), "");
    assert.equal(new URL(host.urlWithParams, "https://admin.test").searchParams.get("__tenant"), "");
    const explicit = send(current.clone({ setHeaders: { __tenant: "north" } }));
    assert.equal(explicit.urlWithParams, "/graphql");
    assert.equal(explicit.headers.get("__tenant"), "north");
    for (const req of [new HttpRequest("GET", "/graphql?__tenant=west"), current.clone({ setParams: { __tenant: "west" } })])
      assert.equal(send(req).urlWithParams, "/graphql?__tenant=west");
    selection = { status: "active", code: "south" };
    assert.equal(send(current).headers.get("__tenant"), "south");
    const explicitHost = send(current.clone({ setHeaders: { __tenant: "" } }));
    assert.equal(explicitHost.urlWithParams, "/graphql?__tenant=");
    const redirect = "/graphql?next=/other?foo=1&__tenant=north";
    assert.equal(send(new HttpRequest("GET", redirect, { headers: explicitHost.headers })).urlWithParams, redirect);
    handler.shouldAttachTenant = () => false;
    assert.equal(send(current).headers.has("__tenant"), false);
  });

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

  it("leaves a silent 401 to the calling page and still prompts for an ordinary 401", () => {
    const { GeexHttpInterceptor } = loadInterceptor();
    let prompts = 0;
    const handler = Object.assign(Object.create(GeexHttpInterceptor.prototype), {
      onUnauthorized: () => prompts++,
    });
    handler.handleHttpStatus({ status: 401 }, true);
    assert.equal(prompts, 0);
    handler.handleHttpStatus({ status: 401 }, false);
    assert.equal(prompts, 1);
  });

  it("shows validation details for HTTP 400 and preserves fallbacks and silent requests", () => {
    class HttpErrorResponse {}
    const { GeexHttpInterceptor } = loadInterceptor(HttpErrorResponse);
    const displayed = [];
    const handler = Object.assign(Object.create(GeexHttpInterceptor.prototype), {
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

  it("leaves only the generic fallback to a creation that checks its own outcome", () => {
    class HttpErrorResponse {}
    const { GeexHttpInterceptor } = loadInterceptor(HttpErrorResponse);
    const messages = [];
    const handler = Object.assign(Object.create(GeexHttpInterceptor.prototype), {
      statusMessages: { 502: "Bad gateway" },
      I18N: { Geex: { http: { unknown: "Retry", status: { get: (_, fallback) => fallback } } } },
      notifyHttpError: (status, message) => messages.push([status, message]),
    });
    const report = (status, creating, code) => handler.checkStatus(Object.assign(new HttpErrorResponse(), {
      status, error: { errors: [{ message: "Rejected", extensions: { code } }] },
    }), false, creating);
    report(0, false);
    report(0, true);
    report(408, true);
    report(401, true);
    report(400, true, "VALIDATION_ERROR");
    report(409, true, "Conflict");
    report(502, true);
    assert.deepEqual(messages, [[0, "Retry"], [400, "Rejected"], [409, "Rejected"], [502, "Bad gateway"]]);
  });

  it("skips stale draft notifications without swallowing HTTP errors or session expiry", async () => {
    await import("@angular/compiler");
    const { HttpContext, HttpContextToken, HttpErrorResponse } = await import("@angular/common/http");
    const { MutationRequest, CURRENT_CREATE_DRAFT } = await import("./create-result.ts");
    const { GeexHttpInterceptor } = loadInterceptor(HttpErrorResponse, undefined, {
      HttpContext, CURRENT_CREATE_DRAFT, SILENT_REQUEST: new HttpContextToken(() => false), throwError,
    });
    let active = true, expired = 0;
    const messages = [];
    const handler = Object.assign(Object.create(GeexHttpInterceptor.prototype), {
      appInit: { done: true }, statusMessages: {}, onUnauthorized: () => expired++,
      I18N: { Geex: { http: { error: "HTTP {status}" } } },
      injector: { get: () => ({ error: (_, text) => messages.push(text) }) },
    });
    const context = new MutationRequest(() => active).forCreate();
    const report = async status => {
      const error = new HttpErrorResponse({ status, error: { errors: [{ message: "conflict" }] } });
      const result = handler.handleData(error, { context: context.httpContext });
      await assert.rejects(firstValueFrom(result), actual => actual === error);
    };
    const graphql = () => handler.handleGraphQLErrors({
      operation: { getContext: () => context }, graphQLErrors: [{ message: "validation" }],
    });
    await report(409);
    graphql();
    assert.deepEqual(messages, ["conflict", "validation"]);
    active = false;
    await report(409);
    graphql();
    await report(401);
    assert.equal(expired, 1);
    assert.deepEqual(messages, ["conflict", "validation"]);
  });

  it("lets the startup error page report failed requests and keeps ordinary notifications", async () => {
    const { GeexHttpInterceptor } = loadInterceptor();
    for (const url of ["/custom/500", "/orders"]) {
      const init = Promise.withResolvers();
      const messages = [];
      const handler = Object.assign(Object.create(GeexHttpInterceptor.prototype), {
        appInit: { done: false, donePromise: init.promise },
        exception500Url: "/custom/500",
        injector: { get: () => ({ url, error: title => messages.push(title) }) },
        I18N: { Geex: { http: { error: "HTTP {status}" } } },
      });
      handler.notifyHttpError(503, "Unavailable");
      handler.handleGraphQLErrors({ graphQLErrors: [{ message: "No data" }] });
      assert.deepEqual(messages, []);
      handler.appInit.done = true;
      init.resolve();
      await init.promise;
      assert.deepEqual(messages, url === "/orders" ? ["HTTP 503", "HTTP 200"] : []);
      handler.notifyHttpError(409, "Conflict");
      assert.equal(messages.at(-1), "HTTP 409");
    }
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
