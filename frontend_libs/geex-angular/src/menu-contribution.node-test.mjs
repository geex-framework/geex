import assert from "node:assert/strict";
import { register } from "node:module";
import { it } from "node:test";
import "@angular/compiler";
import { DOCUMENT } from "@angular/common";
import { computed, createEnvironmentInjector, Injector, NgZone } from "@angular/core";
import { Router } from "@angular/router";
import { ReuseTabComponent, ReuseTabService } from "@delon/abc/reuse-tab";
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

function tabBar(t, items, url, data = {}) {
  const router = { url, routerState: { snapshot: { root: { firstChild: { data } } } } };
  const cache = new Map();
  const injector = createEnvironmentInjector([
    AlainConfigService, ACLService, MenuService, api.GeexTabPolicy, api.GeexTabsDirective,
    { provide: ALAIN_I18N_TOKEN, useValue: { change: EMPTY, fanyi: key => key } },
    { provide: api.GEEX_TAB_DEFAULTS, useValue: { menu: "path", other: "full" } },
    { provide: DOCUMENT, useValue: new EventTarget() },
    { provide: NgZone, useValue: { runOutsideAngular: fn => fn() } },
    { provide: Router, useValue: router },
    { provide: ReuseTabComponent, useValue: {} },
    { provide: ReuseTabService, useValue: {
      get: key => cache.get(key), getTruthRoute: ReuseTabService.prototype.getTruthRoute,
    } },
    { provide: api.GeexTabService, useValue: {} },
  ], Injector.NULL);
  t.after(() => injector.destroy());
  const menus = injector.get(MenuService);
  menus.add(items);
  const tabs = injector.get(api.GeexTabsDirective);
  return { menus, cache, policy: injector.get(api.GeexTabPolicy), icon: (key = url) => tabs.icon({ url: key }) };
}

it("uses each tab's own route icon before its matching menu, including cached pages", t => {
  const { icon, cache } = tabBar(t, [{ link: "/users", icon: "anticon-user" }], "/users", { pageIcon: "team" });
  cache.set("/users/edit/4", { _snapshot: { firstChild: { data: { pageIcon: "edit" } } } });
  assert.equal(icon(), "team");
  assert.equal(icon("/users/edit/4"), "edit");
});

it("keeps a text-only tab when pageIcon is false even with a menu icon", t => {
  const { icon } = tabBar(t, [{ link: "/users", icon: "anticon-user" }], "/users", { pageIcon: false });
  assert.equal(icon(), undefined);
});

it("matches menu icons and default tab reuse by exact path across filters and fragments", t => {
  const url = "/identity/user?page=2#row";
  const { icon, policy } = tabBar(t, [{ icon: "anticon-team", children: [
    { link: "/identity/user", icon: "anticon anticon-user" },
  ] }], url);
  assert.equal(icon(), "user");
  assert.equal(policy.key(url), "/identity/user");
  assert.equal(policy.key(url, { routeConfig: { data: { tab: { reuse: "full" } } } }), url);
  for (const path of ["/identity/user/edit/4?from=2", "/identity/users?from=2"]) {
    assert.equal(icon(path), undefined);
    assert.equal(policy.key(path), path);
  }
});

it("inherits only the direct parent of an exact menu target", t => {
  const { icon } = tabBar(t, [{ icon: "anticon-audit", children: [
    { link: "/flows/inbox" }, { children: [{ link: "/flows/tags" }] },
  ] }], "/flows/inbox");
  assert.equal(icon(), "audit");
  assert.equal(icon("/flows/inbox/42"), undefined);
  assert.equal(icon("/flows/tags"), undefined);
});

it("updates background tab icons when the effective menu changes or is cleared", t => {
  const { menus, icon, cache } = tabBar(t, [{ link: "/jobs", icon: "anticon-schedule" }], "/other", { pageIcon: "edit" });
  cache.set("/jobs", { _snapshot: { data: {} } });
  const backgroundIcon = computed(() => icon("/jobs"));
  assert.equal(backgroundIcon(), "schedule");
  menus.menus[0].icon = "anticon-clock-circle";
  menus.resume();
  assert.equal(backgroundIcon(), "clock-circle");
  menus.add([{ link: "/jobs", icon: { type: "icon", value: "file-search" } }]);
  assert.equal(backgroundIcon(), "file-search");
  menus.clear();
  assert.equal(backgroundIcon(), undefined);
});

it("never passes a custom image, class, SVG or iconfont to nzType", t => {
  const { icon } = tabBar(t, [
    { link: "/image", icon: "https://example.test/icon.png" },
    { link: "/class", icon: "custom-icon" },
    { link: "/svg", icon: { type: "svg", value: "<svg/>" } },
    { link: "/font", icon: { type: "iconfont", iconfont: "custom" } },
  ], "/image");
  for (const path of ["/image", "/class", "/svg", "/font"]) assert.equal(icon(path), undefined);
});
