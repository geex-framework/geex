import { describe, it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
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
      get: token => token === oauth ? oauth : { query: async () => ({ data: { currentUser: await profile() } }) },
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

  it("keeps the new account when an earlier organization refresh completes after sign-in", { timeout: 3000 }, async () => {
    const late = Promise.withResolvers();
    const started = Promise.withResolvers();
    let profile = { id: "first" };
    const auth = createModule({
      hasValidAccessToken: () => true,
      loadDiscoveryDocument: async () => {},
      loadUserProfile: async () => {},
    }, () => {
      if (profile === late.promise) started.resolve();
      return profile;
    });
    await auth.init();
    profile = late.promise;
    const membership = auth.init(true, { userCacheOnly: true });
    await started.promise;
    profile = { id: "next" };
    await auth.init(true);
    assert.equal(auth.user().id, "next");
    late.resolve({ id: "first" });
    await membership;
    assert.equal(auth.user().id, "next");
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
    assert.match(source, /provide: OAuthStorage, useExisting: GeexOAuthStorage/);
  });
});
