import assert from "node:assert/strict";
import { register } from "node:module";
import { it } from "node:test";
import "@angular/compiler";
import { createEnvironmentInjector, Injector } from "@angular/core";
import { Router } from "@angular/router";
import { ACLService } from "@delon/acl";
import { ALAIN_I18N_TOKEN, MenuService, SettingsService } from "@delon/theme";
import { AlainConfigService } from "@delon/util/config";
import { OAuthService } from "angular-oauth2-oidc";
import { NzModalService } from "ng-zorro-antd/modal";
import { EMPTY, of, throwError } from "rxjs";

globalThis.window = { addEventListener() {}, removeEventListener() {} };
globalThis.location = new URL("https://admin.example.test/orders");
globalThis.history = { state: null };

register("./test-loader.mjs", import.meta.url);
const api = await import("@geexcode/geex-angular");

it("only caches successful module discovery and shares the request across consumers", async () => {
  let reads = 0;
  const activation = new api.GeexModuleActivation({ get(token) {
    assert.equal(token, api.SilentApollo);
    return { query({ query, fetchPolicy }) {
      assert.equal(query.definitions[0].selectionSet.selections[0].name.value, "enabledModules");
      assert.equal(fetchPolicy, "no-cache");
      switch (++reads) {
        case 1: return throwError(() => new Error("offline"));
        case 2: return of({ data: {} });
        default: return of({ data: { enabledModules: ["identity", "multiTenant"] } });
      }
    } };
  } });
  const tenants = activation.enabled("multiTenant");
  assert.equal(tenants(), false);
  await assert.rejects(activation.load(), /offline/);
  await assert.rejects(activation.load(), /enabledModules/);
  await Promise.all([activation.load(), activation.load()]);
  await activation.load();
  assert.equal(tenants(), true);
  assert.equal(activation.enabled("payments")(), false);
  assert.equal(reads, 3);
});

async function signIn(t, menu) {
  const value = (provide, useValue) => ({ provide, useValue });
  const contribute = resolve => ({ provide: api.GEEX_MENU_CONTRIBUTIONS, multi: true, useValue: { resolve } });
  const injector = createEnvironmentInjector([
    ...api.provideGeexStartup({ oauth: { getConfig: () => ({}) } }),
    ...api.provideGeexMenus([{ text: "Home", link: "/home", group: false }]),
    AlainConfigService, ACLService, MenuService, api.GeexAuthLogin,
    api.GeexModuleActivation, value(api.SilentApollo, { query: () => of({ data: { enabledModules: [] } }) }),
    value(ALAIN_I18N_TOKEN, { change: EMPTY, fanyi: key => key }),
    value(api.Geex, {
      async init() {},
      authentication: { user: () => ({ id: "alice", permissions: ["settings.read"] }) },
      settings: { settings: () => [{ name: "AppAppMenu", value: menu }] },
    }),
    value(OAuthService, {
      configure() {}, setupAutomaticSilentRefresh() {}, initSessionCheck() {},
      hasValidAccessToken: () => true, events: EMPTY,
    }),
    value(SettingsService, { setUser() {}, layout: {} }),
    value(Router, { navigateByUrl: url => assert.fail("Unexpected redirect to " + url) }),
    value(NzModalService, {}),
    value(api.GEEX_LOGIN_PATH, "/login"),
    value(api.GEEX_AFTER_LOGIN_NAVIGATE, () => {}),
    value(api.GEEX_EXCEPTION_500_PATH, "/500"),
    value(api.GEEX_SUPER_ADMIN_USER_ID, "admin"),
    value(api.GEEX_SESSION_TERMINATED_COPY, {}),
    value(api.GEEX_I18N, { Geex: { systemConfig: "System" } }),
    contribute(async () => [{ text: "Settings", link: "/settings", acl: "settings.read" }]),
    contribute(async user => [{ text: "My inbox", link: "/inbox/" + user.id }]),
  ], Injector.NULL);
  t.after(() => injector.destroy());
  const startup = injector.get(api.GeexStartupService);
  await Promise.all([startup.load(), startup.load()]);
  return injector.get(MenuService);
}

it("preserves the active menu and makes each contributed route navigable once after sign-in", async t => {
  const menus = await signIn(t, [
    { text: "Orders", link: "/orders", group: false },
    { text: "Admin", group: true, children: [{ link: "/settings", hide: true }] },
  ]);
  assert.deepEqual(menus.menus.map(item => item.text), ["Orders", "Admin"]);
  assert.deepEqual(menus.menus[1].children.map(item => item.link), ["/settings", "/inbox/alice"]);
  assert.equal(menus.getDefaultRedirect({ redirectUrl: "/settings" }), "/settings");
  assert.deepEqual(menus.getPathByUrl("/inbox/alice").map(item => item.group), [true, false]);
});

it("keeps built-in navigation and groups contributed links when no menu is configured", async t => {
  const menus = await signIn(t, null);
  assert.equal(menus.getDefaultRedirect(), "/home");
  for (const link of ["/settings", "/inbox/alice"]) {
    assert.deepEqual(menus.getPathByUrl(link).map(item => item.group), [true, false]);
    assert.equal(menus.getDefaultRedirect({ redirectUrl: link }), link);
  }
});
