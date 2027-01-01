import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import ts from "typescript";
import { compileFunction } from "node:vm";
import { createRequire } from "node:module";
import "@angular/compiler";
import { DestroyRef, Injector } from "@angular/core";
import { ACLService } from "@delon/acl";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

  function load(file, bindings) {
    const source = fs.readFileSync(path.join(__dirname, file), "utf8");
    const { outputText } = ts.transpileModule(source, {
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, experimentalDecorators: true },
    });
    compileFunction(outputText, ["exports", "require"])(bindings, () => bindings);
  }

describe("provideGeexAuthorization", () => {
  it("registers the authorization module and thin adapters", () => {
    const provide = fs.readFileSync(path.join(__dirname, "provide-geex-authorization.ts"), "utf8");
    assert.match(provide, /GEEX_AUTHORIZATION_OPTIONS/);
    assert.match(provide, /provideGeexModuleContribution/);
    assert.match(provide, /authorization:\s*\(options\.createAuthorizationModule/);
    assert.match(provide, /AuthorizeGuard/);
    assert.match(provide, /makeEnvironmentProviders/);
    assert.match(
      provide,
      /provideGeexAuthorization\(\) requires provideGeexMultiTenant\(\) and provideGeexAuthentication\(\) to be registered first/,
    );

    const api = fs.readFileSync(path.join(__dirname, "public-api.ts"), "utf8");
    assert.match(api, /authorization\.types/);
    assert.match(api, /authorize\.guard/);
  });

  it("leaves the first automatic redirect to the issuer and otherwise redirects anonymous users to login", async () => {
    const bindings = {
      OAuthService: Symbol(), Router: Symbol(), GeexStartupService: Symbol(), GEEX_LOGIN_PATH: Symbol(),
    };
    load("authorization.module.ts", bindings);
    let pending = true;
    const startup = { consumeAutoLoginRedirect() {
      const current = pending;
      pending = false;
      return current;
    } };
    for (const provideStartup of [true, false]) {
      const injector = Injector.create({ providers: [
        { provide: bindings.OAuthService, useValue: { hasValidAccessToken: () => false } },
        { provide: bindings.Router, useValue: { parseUrl: url => url } },
        { provide: bindings.GEEX_LOGIN_PATH, useValue: "/auth/login" },
        ...(provideStartup ? [{ provide: bindings.GeexStartupService, useValue: startup }] : []),
      ] });
      try {
        const module = bindings.createAuthorizationModule(injector);
        const state = { url: "/orders?id=42#lines" };
        if (provideStartup) assert.equal(await module.canActivate(null, state), false);
        assert.equal(await module.canActivate(null, state), "/auth/login?redirect_uri=%2Forders%3Fid%3D42%23lines");
      } finally {
        injector.destroy();
      }
    }
  });

  it("defers the departing route for a valid session and keeps subsequent tenant checks", async () => {
    const bindings = {
      OAuthService: Symbol(), Router: Symbol(), GeexStartupService: Symbol(), GEEX_SUPER_ADMIN_USER_ID: Symbol(),
      geex: { multiTenant: { current: () => ({ code: "east" }) } },
    };
    load("authorization.module.ts", bindings);
    const claims = { sub: "worker", __tenant: "east" };
    let pending = true;
    const injector = Injector.create({ providers: [
      { provide: bindings.GeexStartupService, useValue: { consumeAutoLoginRedirect() {
        const current = pending;
        pending = false;
        return current;
      } } },
      { provide: bindings.OAuthService, useValue: { hasValidAccessToken: () => true, getIdentityClaims: () => claims } },
      { provide: bindings.GEEX_SUPER_ADMIN_USER_ID, useValue: "admin" },
      { provide: bindings.Router, useValue: { parseUrl: url => url } },
    ] });
    try {
      const module = bindings.createAuthorizationModule(injector);
      const state = { url: "/messaging/unread?code=handover&state=night#pending" };
      assert.equal(await module.canActivate(null, state), false);
      assert.equal(await module.canActivate(null, state), true);
      claims.__tenant = "west";
      assert.equal(await module.canActivate(null, state), "/exception/403");
    } finally {
      injector.destroy();
    }
  });

  it("waits for module startup before reading the user and persists subsequent permission changes once", async () => {
    let requests = 0;
    const writes = [];
    const geex = { authentication: { init: async () => { requests++; }, user: () => ({ id: "a" }) } };
    const bindings = { geex, ACLService, DestroyRef, Injectable: () => type => type };
    load("local-storage-acl.service.ts", bindings);
    load("authorization.module.ts", bindings);
    const { AlainConfigService } = createRequire(import.meta.resolve("@delon/acl"))("@delon/util/config");
    const injector = Injector.create({ providers: [
      { provide: AlainConfigService, useValue: { merge: (_, defaults) => defaults } },
      { provide: ACLService, useFactory: () => bindings.LocalStorageACLService.new(injector) },
    ] });
    try {
      const module = geex.authorization = bindings.createAuthorizationModule(injector);
      module.loadAcl = () => ({ roles: ["saved"], abilities: [3], full: false });
      module.persistAcl = data => writes.push(data);
      const acl = injector.get(ACLService);
      await Promise.resolve();
      assert.equal(requests, 0);
      assert.equal(acl.can("saved"), false);
      await module.init();
      assert.equal(requests, 1);
      assert.equal(acl.can("saved"), true);
      assert.equal(acl.canAbility(3), true);
      await module.init(true);
      const previous = writes.length;
      acl.setRole(["live"]);
      assert.equal(writes.length, previous + 1);
      assert.deepEqual(writes.at(-1).roles, ["live"]);
      assert.equal(acl.can("saved"), false);
    } finally {
      injector.destroy();
    }
  });

  it("keeps business logic on the module, not the guard", () => {
    const module = fs.readFileSync(path.join(__dirname, "authorization.module.ts"), "utf8");
    assert.match(module, /geex\["multiTenant"\]/);
    assert.match(module, /GEEX_SUPER_ADMIN_USER_ID/);

    const guard = fs.readFileSync(path.join(__dirname, "authorize.guard.ts"), "utf8");
    assert.match(guard, /geex\.authorization\.canActivate/);
    assert.doesNotMatch(guard, /OAuthService/);
  });
});
