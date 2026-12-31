import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { register } from "node:module";
import "@angular/compiler";
import { createEnvironmentInjector, Injector, provideZonelessChangeDetection } from "@angular/core";
import { InMemoryCache } from "@apollo/client";
import { MockLink } from "@apollo/client/testing";
import { OAuthService } from "angular-oauth2-oidc";
import { provideApollo } from "apollo-angular";

globalThis.window = { addEventListener() {}, removeEventListener() {} };
register("../../geex-angular/src/test-loader.mjs", import.meta.url);
const { Geex, GeexAuthLogin, provideGeexCommon } = await import("@geexcode/geex-angular");
const { provideGeexAuthenticationWechat, RESOLVE_LOGIN } = await import("@geexcode/geex-extensions-authentication-wechat");

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("provideGeexAuthenticationWechat", () => {
  it("registers the authenticationWechat module through core module contributions", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-authentication-wechat.ts"), "utf8");
    assert.match(source, /GEEX_AUTHENTICATION_WECHAT_OPTIONS/);
    assert.match(source, /provideGeexModuleContribution/);
    assert.match(source, /\(\{\s*authenticationWechat:/);
    assert.match(source, /EnvironmentProviders/);
    assert.match(source, /makeEnvironmentProviders/);
  });

  it("uses core-owned GeexModule contracts", () => {
    const types = fs.readFileSync(path.join(__dirname, "authentication-wechat.types.ts"), "utf8");
    assert.match(types, /from "@geexcode\/geex-angular"/);
    assert.match(types, /declare module "@geexcode\/geex-angular"/);
    assert.match(types, /authenticationWechat:/);
  });
});

describe("Mini program sign-in", () => {
  const loginProvider = "WechatMiniProgram";
  const session = { token: "issued-session", userId: "alice", loginProvider };

  async function start(t, responses) {
    const redirects = [];
    const link = new MockLink(Object.entries(responses).map(([code, result]) => ({
      request: { query: RESOLVE_LOGIN, variables: { loginProvider, code } },
      result: { data: { resolveLogin: { session: null, displayName: "Alice", userLoginLinkToken: null, ...result } } },
      delay: 0,
    })));
    const injector = createEnvironmentInjector([
      provideGeexCommon(),
      GeexAuthLogin,
      provideGeexAuthenticationWechat({ webAppId: "web", redirectUri: "https://admin.example.test/login" }),
      provideApollo(() => ({ cache: new InMemoryCache(), link })),
      provideZonelessChangeDetection(),
      { provide: OAuthService, useValue: { initCodeFlow: (target, params) => redirects.push({ target, params }) } },
    ], Injector.NULL);
    t.after(() => injector.destroy());
    const geex = injector.get(Geex);
    await geex.init();
    return { wechat: geex.authenticationWechat, redirects };
  }

  it("continues to the requested page with the linked account's session", async t => {
    const target = "/orders/42?tab=payment#refund";
    const { wechat, redirects } = await start(t, { linked: { isLinked: true, session } });
    const result = await wechat.loginWithMiniProgramCode("linked", target);
    assert.equal(result.session.userId, "alice");
    assert.deepEqual(redirects, [{ target, params: { access_token: session.token } }]);
  });

  it("keeps an unlinked identity on the binding path without starting a session", async t => {
    const { wechat, redirects } = await start(t, { first: { isLinked: false, userLoginLinkToken: "binding-only" } });
    const result = await wechat.loginWithMiniProgramCode("first");
    assert.equal(result.userLoginLinkToken, "binding-only");
    assert.equal(result.displayName, "Alice");
    assert.deepEqual(redirects, []);
  });

  it("rejects incomplete sign-in results and can resume with a fresh code", async t => {
    const { wechat, redirects } = await start(t, {
      missingSession: { isLinked: true },
      missingTicket: { isLinked: false },
      fresh: { isLinked: true, session },
    });
    await assert.rejects(wechat.loginWithMiniProgramCode("missingSession"));
    await assert.rejects(wechat.loginWithMiniProgramCode("missingTicket"));
    assert.deepEqual(redirects, []);
    await wechat.loginWithMiniProgramCode("fresh");
    assert.deepEqual(redirects, [{ target: "/", params: { access_token: session.token } }]);
  });
});
