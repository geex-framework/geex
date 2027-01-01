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
  return {
    menus, cache, policy: injector.get(api.GeexTabPolicy),
    icon: (key = url) => tabs.prefixIcon({ url: key }),
    suffix: (key = url) => tabs.suffixIcon({ url: key }),
  };
}

it("uses each tab's own route icon before its matching menu, including cached pages", t => {
  const { icon, cache } = tabBar(t, [{ link: "/users", icon: "anticon-user" }], "/users", { prefixIcon: "team" });
  cache.set("/users/edit/4", { _snapshot: { firstChild: { data: { prefixIcon: "edit" } } } });
  assert.equal(icon(), "team");
  assert.equal(icon("/users/edit/4"), "edit");
});

it("allows the prefix and suffix to be turned off independently", t => {
  const { icon, suffix } = tabBar(t, [{ link: "/users", icon: "anticon-user" }], "/users", {
    prefixIcon: false, suffixIcon: "star",
  });
  assert.equal(icon(), undefined);
  assert.equal(suffix(), "star");
  const plain = tabBar(t, [{ link: "/users", icon: "anticon-user" }], "/users", {
    prefixIcon: false, suffixIcon: false,
  });
  assert.equal(plain.icon(), undefined);
  assert.equal(plain.suffix(), undefined);
});

it("applies the menu icon to child paths while keeping menu tab reuse exact", t => {
  const url = "/identity/user?page=2#row";
  const { icon, policy } = tabBar(t, [{ icon: "anticon-team", children: [
    { link: "/identity/user", icon: "anticon anticon-user" },
  ] }], url);
  assert.equal(icon(), "user");
  assert.equal(policy.key(url), "/identity/user");
  assert.equal(policy.key(url, { routeConfig: { data: { tab: { reuse: "full" } } } }), url);
  const edit = "/identity/user/edit/4?from=2#profile";
  assert.equal(icon(edit), "user");
  assert.equal(policy.key(edit), edit);
  assert.equal(icon("/identity/users?from=2"), undefined);
  assert.equal(icon("/identity/user-log/4"), undefined);
});

it("prefers the longest menu path and ignores root and partial segment prefixes", t => {
  const { icon } = tabBar(t, [
    { link: "/", icon: "anticon-home" },
    { link: "/flows", icon: "anticon-audit" },
    { link: "/flows/inbox", icon: "anticon-inbox" },
  ], "/flows/inbox/42/edit?next=/flows#title");
  assert.equal(icon(), "inbox");
  assert.equal(icon("/flows/inbox"), "inbox");
  assert.equal(icon("/flows/inbox-old/42"), "audit");
  assert.equal(icon("/flow/1"), undefined);
  assert.equal(icon("/"), "home");
});

it("inherits only the direct parent of the matched menu target", t => {
  const { icon } = tabBar(t, [{ icon: "anticon-audit", children: [
    { link: "/flows/inbox" }, { children: [{ link: "/flows/tags" }] },
  ] }], "/flows/inbox");
  assert.equal(icon(), "audit");
  assert.equal(icon("/flows/inbox/42"), "audit");
  assert.equal(icon("/flows/tags"), undefined);
  assert.equal(icon("/flows/tags/42"), undefined);
});

it("uses per-route suffix overrides independently of menu icons, including cached pages", t => {
  const { icon, suffix, cache } = tabBar(t, [{ link: "/jobs", icon: "anticon-clock-circle" }], "/jobs/1", {
    suffixIcon: "  star  ",
  });
  cache.set("/jobs/2", { _snapshot: { firstChild: { data: { suffixIcon: false } } } });
  cache.set("/jobs/3", { _snapshot: { firstChild: { data: { suffixIcon: "file-search" } } } });
  assert.equal(icon(), "clock-circle");
  assert.equal(suffix(), "star");
  assert.equal(icon("/jobs/2"), "clock-circle");
  assert.equal(suffix("/jobs/2"), undefined);
  assert.equal(suffix("/jobs/3"), "file-search");
  assert.equal(suffix("/jobs/not-open"), undefined);
});

it("updates background tab icons when the effective menu changes or is cleared", t => {
  const { menus, icon, cache } = tabBar(t, [{ link: "/jobs", icon: "anticon-schedule" }], "/other", { prefixIcon: "edit" });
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
