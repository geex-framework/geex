import assert from "node:assert/strict";
import fs from "node:fs";
import { createRequire, register } from "node:module";
import { describe, it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import "@angular/compiler";
import { createEnvironmentInjector, Injector } from "@angular/core";
import { Router } from "@angular/router";
import { ACLService } from "@delon/acl";
import { SettingsService } from "@delon/theme";
import { OAuthService } from "angular-oauth2-oidc";
import { Apollo } from "apollo-angular";
import { of } from "rxjs";
import { GeexOAuthStorage } from "./oauth-storage.ts";

const require = createRequire(import.meta.url);
const { outputText } = ts.transpileModule(fs.readFileSync(new URL("login.ts", import.meta.url), "utf8"), {
  compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true },
});
const login = {};
vm.compileFunction(outputText, ["exports", "require"])(login, name =>
  name === "./oauth-storage" ? { GeexOAuthStorage } : require(name));
const { GeexAuthLogin } = login;

globalThis.window = { addEventListener() {}, removeEventListener() {} };
globalThis.location = new URL("https://admin.example.test/orders");
globalThis.history = { state: null };
register("../test-loader.mjs", import.meta.url);
const api = await import("@geexcode/geex-angular");

describe("GeexAuthLogout", () => {
  function session(t, logoutUrl, accepted = true) {
    const calls = [];
    const injector = createEnvironmentInjector([
      api.GeexAuthLogout,
      { provide: api.GEEX_I18N, useValue: { Geex: { session: { logoutFailed: "Cancellation rejected" } } } },
      { provide: Apollo, useValue: { mutate: () => of({ data: { cancelAuthentication: accepted } }) } },
      { provide: SettingsService, useValue: { setUser: user => calls.push(user) } },
      { provide: ACLService, useValue: { set: acl => calls.push(acl) } },
      { provide: OAuthService, useValue: { clientId: "admin", logoutUrl, logOut: params => calls.push(params) } },
      { provide: Router, useValue: { navigateByUrl: async url => calls.push(url) } },
      { provide: api.GEEX_LOGIN_PATH, useValue: "/login" },
      { provide: api.GEEX_AFTER_LOGIN_NAVIGATE, useValue: () => calls.push("after login navigation") },
    ], Injector.NULL);
    t.after(() => injector.destroy());
    return { logout: injector.get(api.GeexAuthLogout), calls };
  }

  it("lets the identity server redirect without starting a second login page", async t => {
    const { logout, calls } = session(t, "https://api.example.test/idsvr/endsession");
    await logout.logout();
    assert.deepEqual(calls, [{}, {}, { client_id: "admin" }]);
  });

  it("navigates locally after revocation when there is no end-session endpoint", async t => {
    const { logout, calls } = session(t, "");
    await logout.finishLogout();
    assert.deepEqual(calls, [{}, {}, { client_id: "admin" }, "/login", "after login navigation"]);
  });

  it("retains the current session when cancellation is rejected", async t => {
    const { logout, calls } = session(t, "https://api.example.test/idsvr/endsession", false);
    await assert.rejects(logout.logout(), /Cancellation rejected/);
    assert.deepEqual(calls, []);
  });
});

describe("GeexAuthLogin and GeexOAuthStorage", () => {
  function storage() {
    const data = new Map();
    return {
      setItem: (key, value) => data.set(key, value),
      getItem: key => data.get(key) ?? null,
      removeItem: key => data.delete(key),
    };
  }

  function start(storage, options, authenticated = false) {
    let params;
    const oauth = {
      hasValidAccessToken: () => authenticated,
      initCodeFlow(target, values) {
        assert.equal(target, "/orders/7?tab=invoice#details");
        storage?.setItem("PKCE_verifier", "proof");
        params = values;
      },
    };
    const injector = createEnvironmentInjector([
      GeexAuthLogin,
      ...(storage ? [{ provide: GeexOAuthStorage, useValue: storage }] : []),
      { provide: OAuthService, useValue: oauth },
    ], Injector.NULL);
    try {
      injector.get(GeexAuthLogin).start("/orders/7?tab=invoice#details", options);
      return params;
    } finally {
      injector.destroy();
    }
  }

  it("supports a default challenge without the auth extension but rejects an unavailable tab-only scope", () => {
    assert.deepEqual(start(undefined), {});
    assert.throws(() => start(undefined, { remember: false }), /provideGeexAuthentication/);
  });

  it("starts a new default login in persistent storage after an abandoned tab-only login", () => {
    for (const token of [undefined, "issued"]) {
      const persistent = storage(), tab = storage();
      const initial = new GeexOAuthStorage(persistent, tab);
      assert.deepEqual(start(initial, { remember: false }), { geex_tab_only: "1" });
      assert.equal(persistent.getItem("PKCE_verifier"), null);
      const next = new GeexOAuthStorage(persistent, tab);
      assert.deepEqual(start(next, { token }), token ? { access_token: token } : {});
      assert.equal(persistent.getItem("PKCE_verifier"), "proof");
      new GeexOAuthStorage(persistent, tab).setItem("access_token", "next");
      assert.equal(new GeexOAuthStorage(persistent, storage()).getItem("access_token"), "next");
    }
  });

  it("retains a valid tab-only session during automatic authorization until there is a new login", () => {
    const persistent = storage(), tab = storage();
    const active = new GeexOAuthStorage(persistent, tab);
    start(active, { remember: false, token: "old" });
    active.setItem("access_token", "active");
    assert.deepEqual(start(active, undefined, true), { geex_tab_only: "1" });
    assert.equal(active.getItem("access_token"), "active");
    assert.equal(persistent.getItem("PKCE_verifier"), null);
    assert.deepEqual(start(active, { token: "new" }, true), { access_token: "new" });
    assert.equal(persistent.getItem("PKCE_verifier"), "proof");
  });

  it("remembers the token after restart by default and after switching back", () => {
    const persistent = storage();
    const tab = storage();
    const before = new GeexOAuthStorage(persistent, tab);
    before.setItem("access_token", "initial");
    assert.equal(new GeexOAuthStorage(persistent, storage()).getItem("access_token"), "initial");
    assert.deepEqual(start(before, { remember: false, token: "local" }), { access_token: "local", geex_tab_only: "1" });
    assert.equal(before.getItem("access_token"), null);
    assert.deepEqual(start(before, { remember: true, token: "local" }), { access_token: "local" });
    before.setItem("access_token", "next");
    const after = new GeexOAuthStorage(persistent, storage());
    assert.equal(after.getItem("access_token"), "next");
    after.removeItem("access_token");
    assert.equal(before.getItem("access_token"), null);
  });

  it("keeps temporary PKCE state and tokens across a callback and reload in the same tab only", () => {
    const persistent = storage();
    const tab = storage();
    const before = new GeexOAuthStorage(persistent, tab);
    assert.deepEqual(start(before, { remember: false, token: "local" }), { access_token: "local", geex_tab_only: "1" });
    const callback = new GeexOAuthStorage(persistent, tab);
    assert.equal(callback.getItem("PKCE_verifier"), "proof");
    callback.setItem("access_token", "temporary");
    const after = new GeexOAuthStorage(persistent, tab);
    assert.equal(after.getItem("access_token"), "temporary");
    const other = new GeexOAuthStorage(persistent, storage());
    assert.equal(other.getItem("access_token"), null);
    assert.equal(other.getItem("PKCE_verifier"), null);
    after.removeItem("access_token");
    assert.equal(callback.getItem("access_token"), null);
  });
});
