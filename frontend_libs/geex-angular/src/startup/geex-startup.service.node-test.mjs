import assert from "node:assert/strict";
import { describe, it } from "node:test";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import vm from "node:vm";
import ts from "typescript";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

function startup(href, redirectUri = "https://admin.example/auth/login") {
  const { outputText } = ts.transpileModule(fs.readFileSync(new URL("geex-startup.service.ts", import.meta.url), "utf8"), {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true },
  });
  const exports = {};
  const location = { href, replace: next => { location.href = new URL(next, location.href).href; } };
  const history = { state: {}, replaceState(state, _, next) { this.state = state; location.replace(next); } };
  const items = new Map();
  const sessionStorage = {
    getItem: key => items.get(key) ?? null,
    setItem: (key, value) => items.set(key, value),
    removeItem: key => items.delete(key),
  };
  vm.runInNewContext(outputText, { URL, location, history, sessionStorage, exports, require: () => ({
    GEEX_APP_MENU_SETTING: "AppAppMenu", GEEX_MODULE_CONTRIBUTIONS: "modules", Injectable: () => type => type,
  }) });
  const calls = [];
  const service = Object.assign(Object.create(exports.GeexStartupService.prototype), {
    autoLoginPending: false,
    loginPath: "/auth/login",
    login: { start: target => calls.push(target) },
    oAuthService: {
      hasValidAccessToken: () => false,
      nonceStateSeparator: ";",
      redirectUri, tokenEndpoint: "https://api.example/idsvr/token",
      loadDiscoveryDocument: async () => calls.push("discovery"),
      tryLogin: async () => calls.push("exchange"),
    },
  });
  return { service, calls, location, history, sessionStorage };
}

it("binds the active menu on sign-in and restores built-in entries for empty or unusable legacy settings", async () => {
  const menu = [{ text: "Orders", link: "/orders", group: false }];
  for (const value of [menu, [], null, JSON.stringify(menu), [null], [{ text: "Invalid", children: {} }]]) {
    const { service } = startup("https://admin.example/auth/login");
    let menus;
    Object.assign(service, {
      oAuthService: { hasValidAccessToken: () => true },
      resolveAuthUser: async () => ({ id: "u", permissions: [] }),
      settingsService: { setUser() {}, layout: {} },
      aclService: { setRole() {} },
      geex: { settings: { settings: () => [{ name: "AppAppMenu", value }] } },
      defaultMenus: [{ text: "Home", link: "/" }],
      injector: { get: () => [] },
      menuService: { add: items => menus = items, resume() {} },
      resolveI18nAdapter: () => null,
    });
    await service.bindUiSession();
    assert.equal(menus[0].link, value === menu ? "/orders" : "/");
  }
});

it("filters default, saved and contributed menus after merging, even for a full-access user", async () => {
  for (const saved of [false, true]) {
    const { service } = startup("https://admin.example/");
    const rows = [{ group: true, children: [{ link: "/tenant" }] },
      { group: true, children: [{ link: "/settings" }, { link: "/multi-tenant" }] }];
    let menus;
    Object.assign(service, {
      oAuthService: { hasValidAccessToken: () => true },
      resolveAuthUser: async () => ({ id: "admin" }), superAdminUserId: "admin",
      settingsService: { setUser() {}, layout: {} }, aclService: { setFull() {} },
      geex: { settings: { settings: () => saved ? [{ name: "AppAppMenu", value: rows }] : [] } },
      defaultMenus: saved ? [] : rows,
      injector: { get: token => token === "modules"
        ? [{ isMenuVisible: item => !item.link?.includes("tenant") }]
        : [{ resolve: async () => [{ link: "/settings/tenant/legacy" }] }] },
      menuService: { add: items => menus = items, resume() {} },
      resolveI18nAdapter: () => null,
    });
    await service.bindUiSession();
    assert.equal(menus.length, 1);
    assert.equal(menus[0].children.length, 1);
    assert.equal(menus[0].children[0].link, "/settings");
    assert.equal(rows[1].children.length, 2);
  }
});

describe("Authorization code routing", () => {
  it("leaves code and state filters on a business route intact", async () => {
    for (const search of ["?code=SP123", "?code=SP123&state=active"]) {
      const { service, calls } = startup("https://admin.example/inventory" + search);
      await service.tryOidcCodeCallback();
      assert.deepEqual(calls, []);
    }
  });

  it("uses the configured callback and leaves WeChat callbacks to the login page", async () => {
    for (const endpoint of ["/auth/login", "/authentication/login", "/custom/login"]) {
      const redirect = "https://admin.example" + endpoint;
      const { service, calls } = startup(redirect + "?code=oidc&state=nonce", redirect);
      await service.tryOidcCodeCallback();
      assert.deepEqual(calls, ["discovery", "exchange"]);
      const wechat = startup(redirect + "?code=qr&state=WechatWeb-link", redirect);
      await wechat.service.tryOidcCodeCallback();
      assert.deepEqual(wechat.calls, []);
    }
  });

function boot(href, multiTenant, cookie = "prior") {
  const app = startup(href);
  const { service, calls, location } = app;
    Object.assign(service, {
      activation: { load: async () => {} },
      debuggerBlocker: { init() {} },
      options: { oauth: { getConfig: () => ({}) } },
    injector: { get: () => ({ get: () => cookie }) },
    modalService: { warning: options => { app.warning = options; } },
    I18N: { Geex: {} },
    exception500Url: "/exception/500",
    router: {
      navigateByUrl(url, options = {}) {
        app.navigation = { url, options };
        app.history.replaceState({ ...options.state, navigationId: 2 }, "", url);
        return Promise.resolve(true);
      },
    },
      ensureSessionWatch() {},
    geex: { multiTenant: multiTenant && { enabled: () => true, ...multiTenant },
      ui: { init: async () => calls.push("ui") }, init: async () => calls.push("init") },
      bindUiSession: async () => calls.push("bind"),
    });
    service.oAuthService.configure = () => {};
  return app;
}

it("waits for module discovery before tenant selection, OAuth and session restore", async () => {
  const app = boot("https://admin.example/auth/login?code=one-time&state=s&__tenant=shop", {
    switchTenant: async () => { app.calls.push("switch"); return "applied"; }, ready: () => true,
  });
  const discovery = Promise.withResolvers();
  app.service.activation.load = () => discovery.promise;
  const booting = app.service.load();
  await Promise.resolve();
  assert.deepEqual(app.calls, []);
  discovery.resolve();
  await booting;
  assert.deepEqual(app.calls, ["switch", "discovery", "exchange", "init", "bind"]);
});

it("preserves the original link for retry when discovery fails, without starting a session", async () => {
  const href = "https://admin.example/orders?__tenant=a&_autoLogin=1#row";
  const app = boot(href);
  app.service.activation.load = async () => { throw new Error("offline"); };
  await app.service.load();
  assert.deepEqual(app.calls, []);
  assert.equal(app.navigation.url, "/exception/500");
  assert.equal(app.service.startupRetryUrl, href);
});

it("accepts explicit host links without a tenant switch on single-tenant servers", async () => {
  const app = boot("https://admin.example/orders?__tenant=&q=abc#row", {
    enabled: () => false, ready: () => true, switchTenant: () => assert.fail("unexpected switch"),
  });
  await app.service.load();
  assert.equal(app.location.href, "https://admin.example/orders?q=abc#row");
  assert.deepEqual(app.calls, ["init", "bind"]);
});

it("reserves just the initial guarded navigation for an automatic challenge", async () => {
  for (const signedIn of [false, true]) {
    const direct = boot("https://admin.example/inventory");
    direct.service.oAuthService.hasValidAccessToken = () => signedIn;
    await direct.service.load();
    assert.equal(direct.service.consumeAutoLoginRedirect(), false);

    const automatic = boot("https://admin.example/inventory?_autoLogin=1");
    automatic.service.oAuthService.hasValidAccessToken = () => signedIn;
    await automatic.service.load();
    assert.equal(automatic.service.consumeAutoLoginRedirect(), true);
    assert.equal(automatic.service.consumeAutoLoginRedirect(), false);
  }
});

it("reports the actual startup handoff to modules independently of the one-shot route guard", async () => {
  for (const [url, multiTenant, expected] of [
    ["/messaging/unread?_autoLogin=1", undefined, true],
    ["/messaging/unread", undefined, false],
    ["/messaging/unread?_autoLogin=1", { ready: () => false }, false],
    ["/messaging/unread?__tenant=old&_autoLogin=1", { switchTenant: async () => "superseded", ready: () => true }, false],
  ]) {
    const { service } = boot("https://admin.example" + url, multiTenant);
    service.oAuthService.hasValidAccessToken = () => true;
    let decision;
    service.geex.init = async () => { decision = service.pendingAutoLoginRedirect; };
    await Promise.all([service.load(), service.load()]);
    assert.equal(service.consumeAutoLoginRedirect(), expected);
    assert.equal(await decision, expected);
    assert.equal(service.consumeAutoLoginRedirect(), false);
    assert.equal(service.pendingAutoLoginRedirect, null);
  }
});

it("does not report a handoff when starting automatic authorization throws", async () => {
  const app = boot("https://admin.example/messaging/unread?_autoLogin=1");
  let decision;
  app.service.geex.init = async () => { decision = app.service.pendingAutoLoginRedirect; };
  app.service.login.start = () => { throw new Error("Could not start authorization"); };
  await app.service.load();
  assert.equal(app.navigation.url, "/exception/500");
  assert.equal(await decision, false);
  assert.equal(app.service.consumeAutoLoginRedirect(), false);
});

it("initializes application modules and binds the session before starting automatic login", async () => {
  const { service, calls, location } = boot("https://admin.example/inventory?_autoLogin=1&code=SP123#details");
    await service.load();
    await service.load();
    assert.equal(location.href, "https://admin.example/inventory?code=SP123#details");
    assert.equal(service.oAuthService.redirectUri, "https://admin.example/auth/login");
    assert.deepEqual(calls, ["init", "bind", "/inventory?code=SP123#details"]);
  });

for (const status of ["invalid", "disabled", "unavailable"]) {
  for (const auto of ["", "&_autoLogin=1"]) {
    it(`keeps an existing session out of the failed tenant route (${status}, auto: ${!!auto})`, async () => {
      const href = `https://admin.example/inventory?__tenant=target${auto}&code=SP123#details`;
      const app = boot(href, { switchTenant: async () => status, ready: () => true, init: async () => app.calls.push("tenant") });
      app.service.oAuthService.hasValidAccessToken = () => true;
      await app.service.load();
      await app.service.load();
      assert.deepEqual(app.calls, ["ui", "tenant"]);
      assert.equal(app.service.consumeAutoLoginRedirect(), false);
      assert.equal(app.sessionStorage.getItem("geex.authentication.autoLoginTarget"), null);
      assert.equal(app.location.href, "https://admin.example/auth/login");
      assert.equal(app.service.tenantRecovery.code, "target");
      assert.equal(app.service.tenantRecovery.issue, status);
      assert.equal(app.warning, undefined);
      app.service.tenantRecovery.retry();
      assert.equal(app.location.href, href);
    });
  }
}

it("keeps the retry target across a reload and releases the old route after a manual choice", async () => {
  const href = "https://admin.example/inventory?__tenant=off&_autoLogin=1&ps=10#staff";
  const tenant = { switchTenant: async () => "disabled", init: async () => {}, ready: () => true };
  const app = boot(href, tenant);
  await app.service.load();
  const reload = boot(app.location.href, tenant);
  reload.history.state = { ...app.history.state, navigationId: 1 };
  await reload.service.load();
  assert.deepEqual(reload.calls, ["ui"]);
  assert.equal(reload.service.tenantRecovery.code, "off");
  assert.equal(reload.service.tenantRecovery.issue, "disabled");
  assert.equal(reload.warning, undefined);
  reload.service.tenantRecovery.retry();
  assert.equal(reload.location.href, href);
  const next = boot(app.location.href, tenant);
  next.history.state = { ...app.history.state, navigationId: 42 };
  await next.service.load();
  next.service.tenantRecovery.finish();
  assert.deepEqual({ ...next.history.state }, { navigationId: 42 });
  const login = boot(next.location.href, tenant);
  login.history.state = next.history.state;
  await login.service.load();
  assert.deepEqual(login.calls, ["init", "bind"]);
  assert.equal(login.service.tenantRecovery, undefined);
});

it("keeps recovery available without inventing a cause for legacy or unknown tenant failures", async () => {
  const href = "https://admin.example/inventory?__tenant=target&ps=10#staff";
  for (const state of [{}, { geexTenantIssue: "active" }, { geexTenantIssue: 404 }]) {
    const app = boot("https://admin.example/auth/login", undefined);
    app.history.state = { geexTenantTarget: href, ...state };
    await app.service.load();
    assert.deepEqual(app.calls, ["ui"]);
    assert.equal(app.service.tenantRecovery.issue, "unavailable");
    app.service.tenantRecovery.retry();
    assert.equal(app.location.href, href);
  }
  const missing = boot(href, undefined);
  await missing.service.load();
  assert.equal(missing.service.tenantRecovery.issue, "unavailable");
});

it("does not retry another origin from a restored history entry", async () => {
  const app = boot("https://admin.example/auth/login", undefined);
  app.history.state = { geexTenantTarget: "https://other.example/path?__tenant=x" };
  await app.service.load();
  assert.deepEqual(app.calls, ["init", "bind"]);
  assert.equal(app.service.tenantRecovery, undefined);
});

it("does not recover a superseded tenant or start its challenge", async () => {
  const app = boot("https://admin.example/todo?__tenant=old&_autoLogin=1", {
    switchTenant: async () => "superseded", ready: () => true,
  });
  await app.service.load();
  assert.equal(app.service.tenantRecovery, undefined);
  assert.equal(app.warning, undefined);
  assert.equal(app.service.consumeAutoLoginRedirect(), false);
  assert.deepEqual(app.calls, ["init", "bind"]);
});

it("revalidates a tenant matching the cookie and refuses automatic login for an unusable saved tenant", async () => {
  const app = boot("https://admin.example/todo?__tenant=prior&_autoLogin=1", {
    switchTenant: async () => "disabled", init: async () => {}, ready: () => false,
  });
  await app.service.load();
  assert.equal(app.service.tenantRecovery.issue, "disabled");
  assert.equal(app.warning, undefined);
  assert.deepEqual(app.calls, ["ui"]);
  const saved = boot("https://admin.example/todo?_autoLogin=1", { ready: () => false });
  await saved.service.load();
  assert.deepEqual(saved.calls, ["init", "bind"]);
  assert.equal(saved.service.consumeAutoLoginRedirect(), false);
});

it("offers the failed business link on the configured 500 page, including after refresh", async () => {
  const href = "https://admin.example/orders?code=SP123&state=pending#details";
  const app = boot(href);
  app.service.exception500Url = "/custom/unavailable";
  app.service.geex.init = async () => { throw new Error("Startup failed"); };
  await app.service.load();
  assert.equal(app.navigation.url, "/custom/unavailable");
  assert.equal(app.navigation.options.replaceUrl, true);
  assert.equal(app.service.startupRetryUrl, href);
  const reload = boot(app.location.href);
  reload.service.exception500Url = app.service.exception500Url;
  reload.history.state = app.history.state;
  await reload.service.load();
  assert.equal(reload.service.startupRetryUrl, href);

  const stillFailing = boot(app.location.href);
  stillFailing.service.exception500Url = app.service.exception500Url;
  stillFailing.history.state = app.history.state;
  stillFailing.service.geex.init = app.service.geex.init;
  await stillFailing.service.load();
  assert.equal(stillFailing.service.startupRetryUrl, href);
});

it("does not save or replay an authorization response or the exception page as a startup retry", async () => {
  for (const path of [
    "/auth/login?code=once&state=abc",
    "/auth/login?code=once&state=WechatWebLink",
    "/auth/login#error=denied&state=abc",
    "/exception/500?error=loop",
  ]) {
    const app = boot("https://admin.example" + path);
    app.service.geex.init = async () => { throw new Error("Startup failed"); };
    await app.service.load();
    assert.equal(app.navigation.url, "/exception/500");
    assert.equal(app.history.state.geexStartupTarget, undefined);
    assert.equal(app.service.startupRetryUrl, undefined);
  }
  const app = boot("https://admin.example/exception/500");
  app.service.oAuthService.redirectUri = "https://admin.example/oidc/callback";
  for (const href of [
    "https://admin.example/oidc/callback?code=once",
    "https://admin.example/auth/login?code=once&state=WechatWebLink",
    "https://other.example/orders",
    "https://admin.example/exception/500",
    "invalid url",
    null,
  ]) {
    app.history.state = { geexStartupTarget: href };
    assert.equal(app.service.startupRetryUrl, undefined);
  }
});

it("strips only applied tenant and auto-login controls before starting the challenge", async () => {
  for (const code of ["", "prior", "target"]) {
    const checked = [];
    const app = boot(`https://admin.example/todo?__tenant=${code}&_autoLogin=1&code=SP123#details`, {
      switchTenant: async value => { checked.push(value); return "applied"; }, ready: () => true,
    });
    await app.service.load();
    assert.deepEqual(checked, [code]);
    assert.deepEqual(app.calls, ["init", "bind", "/todo?code=SP123#details"]);
    assert.equal(app.location.href, "https://admin.example/todo?code=SP123#details");
  }
});

it("resumes the active tab on the returning document after an automatic challenge without shared sign-in", async () => {
  const key = "geex.authentication.autoLoginTarget";
  const target = "/messaging/unread?code=handover&state=night#pending";
  const app = boot("https://admin.example/messaging/unread?__tenant=east&_autoLogin=1&code=handover&state=night#pending", {
    switchTenant: async code => { app.calls.push(code); return "applied"; },
    ready: () => true,
  });
  app.service.oAuthService.hasValidAccessToken = () => true;
  await app.service.load();
  assert.deepEqual(app.calls, ["east", "init", "bind", target]);
  assert.equal(app.service.consumeAutoLoginRedirect(), true);
  const pending = app.sessionStorage.getItem(key);
  assert.equal(pending, target);

  const callback = new URL(app.service.oAuthService.redirectUri);
  callback.searchParams.set("error", "access_denied");
  callback.searchParams.set("state", "nonce;" + encodeURIComponent(target));
  const next = boot(callback.href);
  next.sessionStorage.setItem(key, pending);
  next.service.oAuthService.hasValidAccessToken = () => true;
  await next.service.load();
  assert.equal(next.location.href, "https://admin.example" + target);
  assert.equal(next.sessionStorage.getItem(key), null);
  assert.deepEqual(next.calls, ["init", "bind"]);
  assert.equal(next.service.consumeAutoLoginRedirect(), false);
});

it("keeps the tab's original route for manual login after a matching automatic challenge", async () => {
    const target = "/inventory?code=SP123&state=active#details";
    const { service, location } = startup("https://admin.example" + target.replace("#", "&_autoLogin=1#"));
    await service.tryAutoOAuthLogin();
    const callback = new URL(service.oAuthService.redirectUri);
    callback.searchParams.set("error", "access_denied");
    callback.searchParams.set("state", "nonce;" + encodeURIComponent(target));
    location.href = callback.href;
    await service.tryOidcCodeCallback();
    const restored = new URL(location.href);
    assert.equal(restored.pathname, "/auth/login");
    assert.equal(restored.searchParams.get("redirect_uri"), target);
    assert.equal(restored.searchParams.has("error"), false);
    location.href = callback.href;
    await service.tryOidcCodeCallback();
    assert.equal(location.href, callback.href);
  });

  it("leaves errors for unrelated login attempts to the login page", async () => {
    const { service, location, calls } = startup("https://admin.example/inventory?_autoLogin=1&code=SP123");
    await service.tryAutoOAuthLogin();
    const callback = service.oAuthService.redirectUri + "?error=access_denied&state=unrelated";
    location.href = callback;
    await service.tryOidcCodeCallback();
    assert.equal(location.href, callback);
    assert.deepEqual(calls, ["/inventory?code=SP123"]);
  });
});

describe("GeexStartupService", () => {
  it("initializes debugger blocker from startup options", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-startup.service.ts"), "utf8");
    assert.match(source, /this\.debuggerBlocker\.init\(\)/);
    assert.match(source, /this\.options\.oauth\.getConfig\(\)/);
    const types = fs.readFileSync(path.join(__dirname, "types.ts"), "utf8");
    assert.match(types, /blockDebugger\?/);
    assert.doesNotMatch(types, /onDebuggerInit/);
  });

  it("bootstraps OIDC once in a linear pipeline", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-startup.service.ts"), "utf8");
    assert.match(source, /private bootstrapped/);
    assert.match(source, /tryOidcCodeCallback/);
    assert.match(source, /await this\.tryOidcCodeCallback\(\);\s*[\s\S]*this\.ensureSessionWatch\(\);\s*[\s\S]*await this\.geex\.init\(\);\s*[\s\S]*await this\.bindUiSession\(\)/);
    assert.match(source, /WechatWeb/);
    assert.doesNotMatch(source, /geex\.init\(true\)/);
  });

  it("resolves auth user without EmptyError into bootstrap", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-startup.service.ts"), "utf8");
    assert.match(source, /resolveAuthUser/);
    assert.match(source, /readAuthUser/);
    assert.match(source, /defaultValue:\s*undefined/);
    assert.match(source, /currentUser did not resolve/);
  });

  it("loads discovery before tryLogin on OIDC callback", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-startup.service.ts"), "utf8");
    assert.match(
      source,
      /tryOidcCodeCallback[\s\S]*loadDiscoveryDocument\(\);[\s\S]*ensureOAuthTokenEndpoint\(\);[\s\S]*tryLogin\(\)/,
    );
  });

  it("reads menus and well-known setting names", () => {
    const source = fs.readFileSync(path.join(__dirname, "geex-startup.service.ts"), "utf8");
    assert.match(source, /GEEX_DEFAULT_MENUS/);
    assert.doesNotMatch(source, /if\s*\(!settings\.length\)\s*\{?\s*return/);
    assert.match(source, /GEEX_APP_NAME_SETTING/);
    assert.match(source, /GEEX_APP_MENU_SETTING/);
    assert.match(source, /GEEX_LOCALIZATION_DATA_SETTING/);
    assert.match(source, /GEEX_LOCALIZATION_LANGUAGE_SETTING/);
    assert.doesNotMatch(source, /GEEX_SETTINGS_UI_BINDINGS/);
    assert.doesNotMatch(source, /GEEX_I18N_SETTINGS_BINDINGS/);
    assert.doesNotMatch(source, /options\.defaultMenus/);
    assert.doesNotMatch(source, /options\.settingKeys/);
  });
});
