import { describe, it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import { GeexOAuthStorage } from "./geex-oauth-storage.ts";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("provideGeexAuthentication", () => {
  it("registers the authentication module through core module contributions", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-authentication.ts"), "utf8");
    assert.match(source, /GEEX_AUTHENTICATION_OPTIONS/);
    assert.match(source, /provideGeexModuleContribution/);
    assert.match(source, /\(\{\s*authentication:/);
    assert.match(source, /EnvironmentProviders/);
    assert.match(source, /makeEnvironmentProviders/);
  });

  it("uses core-owned GeexModule contracts and depends on identity's User type", () => {
    const types = fs.readFileSync(path.join(__dirname, "authentication.types.ts"), "utf8");
    assert.match(types, /from "@geexcode\/geex-angular"/);
    assert.match(types, /from "@geexcode\/geex-extensions-identity"/);
    assert.match(types, /declare module "@geexcode\/geex-angular"/);
    assert.match(types, /Signal<User \| null>/);
  });

  function createModule(oauth, profile = () => ({ id: "u1" })) {
    const source = fs.readFileSync(path.join(__dirname, "authentication.module.ts"), "utf8");
    const { outputText } = ts.transpileModule(source, {
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
    });
    const exports = {};
    const signal = value => Object.assign(() => value, { set: next => { value = next; } });

    vm.runInNewContext(outputText, {
      exports,
      require: () => ({ signal, guardedSignal: s => s, gql: () => ({}), OAuthService: oauth, firstValueFrom: async x => x }),
    });
    return exports.createAuthenticationModule({
      get: token => token === oauth ? oauth : { query: () => ({ data: { currentUser: profile() } }) },
    });
  }

  it("rejects failed loads, retries and shares a forced profile refresh", async () => {
    let requests = 0;
    const auth = createModule({
      hasValidAccessToken: () => true,
      loadDiscoveryDocument: async () => {},
      loadUserProfile: async () => {
        if (++requests === 1) throw new Error("offline");
      },
    }, () => ({ id: "user" + requests }));
    await assert.rejects(auth.init(), /offline/);
    await auth.init();
    assert.equal(auth.user().id, "user2");
    const pending = auth.init(true);
    assert.equal(auth.user().id, "user2");
    await Promise.all([pending, auth.init(true), auth.init()]);
    assert.equal(auth.user().id, "user3");
    assert.equal(requests, 3);
  });

  it("keeps the latest profile when an earlier account lookup finishes after a refresh", { timeout: 3000 }, async () => {
    const late = Promise.withResolvers();
    const started = Promise.withResolvers();
    let first = true, id = "current";
    const auth = createModule({
      hasValidAccessToken: () => true,
      loadDiscoveryDocument: async () => {},
      loadUserProfile: async () => {
        if (first) {
          first = false;
          started.resolve();
          await late.promise;
          id = "previous";
        }
      },
    }, () => ({ id }));
    const earlier = auth.init();
    await started.promise;
    await auth.init(true);
    assert.equal(auth.user().id, "current");
    late.resolve();
    await earlier;
    assert.equal(auth.user().id, "current");
  });

  it("loads the user once when the OIDC callback completes after anonymous initialization", async () => {
    let valid = false, requests = 0;
    const auth = createModule({
      hasValidAccessToken: () => valid,
      loadDiscoveryDocument: async () => undefined,
      loadUserProfile: async () => { requests++; },
    });
    await auth.init();
    assert.equal(auth.user(), null);
    valid = true;
    await Promise.all([auth.init(), auth.init()]);
    assert.equal(auth.user().id, "u1");
    assert.equal(requests, 1);
  });

  it("restores the current subject without starting another login", () => {
    const module = fs.readFileSync(path.join(__dirname, "authentication.module.ts"), "utf8");
    assert.match(module, /await oAuthService\.loadDiscoveryDocument\(\)/);
    assert.match(module, /await oAuthService\.loadUserProfile\(\)/);
    assert.match(module, /query currentUser/);
    assert.match(module, /fetchPolicy: "no-cache"/);
    assert.doesNotMatch(module, /federateAuthenticate/);
    assert.doesNotMatch(module, /if\s*\(\s*!oAuthService\.userinfoEndpoint\s*\)/);
  });

  it("owns login path / oauth storage wiring", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-authentication.ts"), "utf8");
    assert.match(source, /loginPath/);
    assert.match(source, /GEEX_LOGIN_PATH/);
    assert.doesNotMatch(source, /afterLoginNavigate/);
    assert.doesNotMatch(source, /GEEX_AFTER_LOGIN_NAVIGATE/);
    assert.match(source, /OAuthModule\.forRoot/);
  });
});

describe("GeexOAuthStorage", () => {
  function storage() {
    const data = new Map();
    return {
      setItem: (key, value) => data.set(key, value),
      getItem: key => data.get(key) ?? null,
      removeItem: key => data.delete(key),
    };
  }

  it("remembers the token after restart by default and after switching back", () => {
    const persistent = storage();
    const tab = storage();
    const before = new GeexOAuthStorage(persistent, tab);
    before.setItem("access_token", "initial");
    assert.equal(new GeexOAuthStorage(persistent, storage()).getItem("access_token"), "initial");
    assert.deepEqual(before.loginParameters(false, "local"), { access_token: "local", geex_tab_only: "1" });
    assert.equal(before.getItem("access_token"), null);
    assert.deepEqual(before.loginParameters(true, "local"), { access_token: "local" });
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
    assert.deepEqual(before.loginParameters(false, "local"), { access_token: "local", geex_tab_only: "1" });
    before.setItem("PKCE_verifier", "proof");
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
