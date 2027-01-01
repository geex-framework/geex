import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { register } from "node:module";
import { setImmediate } from "node:timers/promises";
import "@angular/compiler";
import { Injector } from "@angular/core";
import { OAuthService } from "angular-oauth2-oidc";
import { Apollo } from "apollo-angular";
import { of, Subject } from "rxjs";

globalThis.window = { addEventListener() {}, removeEventListener() {} };
register("../../geex-angular/src/test-loader.mjs", import.meta.url);
const { GeexDataChanges, GeexStartupService } = await import("@geexcode/geex-angular");
const { createMessagingModule } = await import("@geexcode/geex-extensions-messaging");

const __dirname = path.dirname(fileURLToPath(import.meta.url));

function inbox(t, startup) {
  const events = new Subject();
  const streams = { onDataChange: new Subject(), onPublicNotify: new Subject(), onPrivateNotify: new Subject() };
  const subscriptions = [];
  let listener, reads = 0;
  const changes = {
    reset() {},
    watch(_, next) { listener = next; return () => { listener = undefined; }; },
    notify() { if (listener?.active()) void listener.check(); },
  };
  const apollo = {
    query() {
      const row = { id: String(++reads), receipt: { id: "delivery", generation: String(reads) } };
      return of({ data: { unreadMessages: { items: [row], totalCount: 1 } } });
    },
    use: () => ({ subscribe({ query }) {
      const name = query.definitions[0].name.value;
      subscriptions.push(name);
      return streams[name];
    } }),
  };
  const injector = Injector.create({ providers: [
    { provide: OAuthService, useValue: { events, hasValidAccessToken: () => true } },
    { provide: Apollo, useValue: apollo },
    { provide: GeexDataChanges, useValue: changes },
    ...(startup ? [{ provide: GeexStartupService, useValue: startup }] : []),
  ] });
  t.after(() => injector.destroy());
  const module = createMessagingModule(injector);
  return { module, apollo, subscriptions, streams, events, watching: () => !!listener };
}

describe("Inbox subscriptions at startup", () => {
  it("loads the authorized snapshot without opening live channels on the departing document", async t => {
    const decision = Promise.withResolvers();
    const app = inbox(t, { pendingAutoLoginRedirect: decision.promise });
    await app.module.init();
    assert.equal(app.module.unreadMessages()[0].id, "1");
    decision.resolve(true);
    await setImmediate();
    assert.deepEqual(app.subscriptions, []);
    assert.equal(app.watching(), false);
  });

  for (const startup of [true, false]) {
    it(`rereads both private and data-change Ready notifications ${startup ? "after startup" : "without startup"}`, async t => {
      const decision = Promise.withResolvers();
      const app = inbox(t, startup && { pendingAutoLoginRedirect: decision.promise });
      await app.module.init();
      if (startup) {
        assert.deepEqual(app.subscriptions, []);
        decision.resolve(false);
        await setImmediate();
      }
      assert.deepEqual(app.subscriptions.sort(), ["onDataChange", "onPrivateNotify", "onPublicNotify"]);
      const ready = { __typename: "SubscriptionReadyClientNotify" };
      app.streams.onPrivateNotify.next({ data: { onPrivateNotify: ready } });
      await setImmediate();
      assert.equal(app.module.unreadMessages()[0].id, "2");
      app.streams.onDataChange.next({ data: { onDataChange: ready } });
      await setImmediate();
      assert.equal(app.module.unreadMessages()[0].id, "3");
    });
  }

  it("does not reopen any channel if logout precedes the startup decision", async t => {
    const decision = Promise.withResolvers();
    const app = inbox(t, { pendingAutoLoginRedirect: decision.promise });
    await app.module.init();
    app.events.next({ type: "logout" });
    decision.resolve(false);
    await setImmediate();
    assert.deepEqual(app.subscriptions, []);
    assert.equal(app.watching(), false);
    assert.deepEqual(app.module.unreadMessages(), []);
  });

  it("discards queued work on token replacement and logout", async t => {
    const decision = Promise.withResolvers();
    const app = inbox(t, { pendingAutoLoginRedirect: decision.promise });
    await app.module.init();
    app.events.next({ type: "token_received" });
    await app.module.init();
    assert.equal(app.module.unreadMessages()[0].id, "2");
    decision.resolve(false);
    await setImmediate();
    assert.equal(app.subscriptions.length, 3);
    app.events.next({ type: "logout" });
    assert.equal(app.watching(), false);
    assert.equal(Object.values(app.streams).some(stream => stream.observed), false);
    assert.deepEqual(app.module.unreadMessages(), []);
  });
});

describe("provideGeexMessaging", () => {
  it("forwards the creation context to the matching request only", async t => {
    const { module, apollo } = inbox(t);
    const calls = [];
    apollo.mutate = options => {
      calls.push(options);
      return of({ data: { createMessage: { id: "message" } } });
    };
    const input = { text: "New", severity: "Info" };
    const httpContext = {};
    const message = await module.createMessage(input, { forCreate: () => ({ httpContext }) });
    assert.equal(message.id, "message");
    assert.equal(calls[0].variables.request, input);
    assert.equal(calls[0].errorPolicy, "none");
    assert.equal(calls[0].context.httpContext, httpContext);
    await module.createMessage(input);
    assert.equal(calls[1].context, undefined);
  });

  it("registers messaging through module contributions with authentication hard dependency", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-messaging.ts"), "utf8");
    assert.match(source, /GEEX_MESSAGING_OPTIONS/);
    assert.match(source, /provideGeexModuleContribution/);
    assert.match(source, /return \{ messaging \}/);
    assert.match(source, /modules\["authentication"\]/);
    assert.match(source, /provideGeexMessaging\(\) requires provideGeexAuthentication\(\)/);
  });

  it("augments GeexModuleMap with messaging", () => {
    const types = fs.readFileSync(path.join(__dirname, "messaging.types.ts"), "utf8");
    assert.match(types, /declare module "@geexcode\/geex-angular"/);
    assert.match(types, /messaging: MessagingModule/);
  });

  it("covers editMessage and deleteMessageDistributions", () => {
    const gql = fs.readFileSync(path.join(__dirname, "graphql.ts"), "utf8");
    assert.match(gql, /editMessage\(/);
    assert.match(gql, /deleteMessageDistributions\(/);
    const types = fs.readFileSync(path.join(__dirname, "messaging.types.ts"), "utf8");
    assert.match(types, /editMessage\(/);
    assert.match(types, /deleteMessageDistributions\(/);
    const moduleSource = fs.readFileSync(path.join(__dirname, "messaging.module.ts"), "utf8");
    assert.match(moduleSource, /async editMessage/);
    assert.match(moduleSource, /async deleteMessageDistributions/);
  });
});
