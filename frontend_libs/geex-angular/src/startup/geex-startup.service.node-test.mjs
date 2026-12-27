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
  const history = { replaceState: (_, __, next) => location.replace(next) };
  const items = new Map();
  const sessionStorage = {
    getItem: key => items.get(key) ?? null,
    setItem: (key, value) => items.set(key, value),
    removeItem: key => items.delete(key),
  };
  vm.runInNewContext(outputText, { URL, location, history, sessionStorage, exports, require: () => ({ GEEX_APP_MENU_SETTING: "AppAppMenu", Injectable: () => type => type }) });
  const calls = [];
  const service = Object.assign(Object.create(exports.GeexStartupService.prototype), {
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
  return { service, calls, location, sessionStorage };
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
      debuggerBlocker: { init() {} },
      options: { oauth: { getConfig: () => ({}) } },
    injector: { get: () => ({ get: () => cookie }) },
    modalService: { warning: options => { app.warning = options; } },
    I18N: { Geex: {} },
    router: { navigateByUrl: url => location.replace(url) },
      ensureSessionWatch() {},
    geex: { multiTenant, init: async () => calls.push("init") },
      bindUiSession: async () => calls.push("bind"),
    });
    service.oAuthService.configure = () => {};
  return app;
}

it("initializes application modules and binds the session before starting automatic login", async () => {
  const { service, calls, location } = boot("https://admin.example/inventory?_autoLogin=1&code=SP123#details");
    await service.load();
    await service.load();
    assert.equal(location.href, "https://admin.example/inventory?code=SP123#details");
    assert.equal(service.oAuthService.redirectUri, "https://admin.example/auth/login");
    assert.deepEqual(calls, ["init", "bind", "/inventory?code=SP123#details"]);
  });

for (const status of ["invalid", "disabled", "unavailable", "superseded"]) {
  it(`skips authorization when the deep-link switch returns ${status}`, async () => {
    const href = "https://admin.example/inventory?__tenant=target&_autoLogin=1&code=SP123#details";
    const app = boot(href, { switchTenant: async () => status, ready: () => true });
    await app.service.load();
    assert.deepEqual(app.calls, ["init", "bind"]);
    assert.equal(app.sessionStorage.getItem("geex.authentication.autoLoginTarget"), null);
    if (status === "superseded") {
      assert.equal(app.warning, undefined);
    } else {
      assert.equal(new URL(app.location.href).pathname, "/auth/login");
      app.warning.nzOnOk();
      assert.equal(app.location.href, href);
    }
  });
}

it("revalidates a tenant matching the cookie and refuses automatic login for an unusable saved tenant", async () => {
  const app = boot("https://admin.example/todo?__tenant=prior&_autoLogin=1", {
    switchTenant: async () => "disabled", ready: () => false,
  });
  await app.service.load();
  assert.ok(app.warning);
  assert.deepEqual(app.calls, ["init", "bind"]);
  const saved = boot("https://admin.example/todo?_autoLogin=1", { ready: () => false });
  await saved.service.load();
  assert.deepEqual(saved.calls, ["init", "bind"]);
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

describe("GeexAuthLogout", () => {
  it("identifies the configured client for post-logout redirect validation after cancellation", () => {
    const source = fs.readFileSync(path.join(__dirname, "../auth/logout.ts"), "utf8");
    assert.match(source, /cancelAuthentication !== true\) throw[\s\S]+oauth\.logOut\(\{ client_id: this\.oauth\.clientId \}\)/);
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
