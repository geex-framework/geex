import { describe, it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("identity.module cache warmup", () => {
  it("queries dedicated cache fields instead of users/orgs", () => {
    const source = fs.readFileSync(path.join(__dirname, "identity.module.ts"), "utf8");
    assert.match(source, /query orgsCache \{\s*orgsCache \{/);
    assert.match(source, /fetchPolicy: "no-cache"/);
    assert.match(source, /query usersCache \{\s*usersCache \{/);
    assert.doesNotMatch(source, /query orgsCache \{ orgs\(/);
    assert.doesNotMatch(source, /query usersCache \{\s*users\(/);
  });
});

function identityFixture() {
  const source = fs.readFileSync(path.join(__dirname, "identity.module.ts"), "utf8");
  const { outputText } = ts.transpileModule(source, {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
  });
  const exports = {};
  const signal = value => Object.assign(() => value, { set: next => { value = next; } });
  const logs = [], writes = [];
  let member = "A", current, query;
  const apollo = {
    query: ({ query: doc }) => {
      const field = doc.includes("orgsCache") ? "orgsCache" : "usersCache";
      logs.push(field);
      if (query && field === "orgsCache") return query;
      return Promise.resolve({ data: { [field]: [{ code: member }] } });
    },
    client: { writeQuery: item => writes.push(item.data) },
  };
  const auth = {
    init: async force => {
      logs.push(force ? "force" : "init");
      if (force || !current) current = { id: "me", orgs: [{ code: member }] };
    },
    user: () => current,
  };
  vm.runInNewContext(outputText, {
    exports, console, require: () => ({
      signal, guardedSignal: s => s, computed: fn => fn, gql: ([doc]) => doc, Apollo: "apollo", SilentApollo: "silent",
      GEEX_SUPER_ADMIN_USER_ID: "admin", isInOrgBranch: (left, right) => left.code === right.code,
      deepCopy: structuredClone, firstValueFrom: x => x,
    }),
  });
  const identity = exports.createIdentityModule({ get: key => key === "apollo" || key === "silent" ? apollo : "configured" },
    () => ({ authentication: auth, multiTenant: { init: async () => {} } }));
  return { identity, logs, writes, user: auth.user, set: (code, result) => { member = code; query = result; } };
}

it("refreshes membership and the tree together and retries after a failed query", async () => {
  const { identity, user, set } = identityFixture();
  await identity.init();
  assert.equal(identity.userOwnedOrgs()[0].code, "A");
  set("B", Promise.reject(new Error("offline")));
  await assert.rejects(identity.init(true), /offline/);
  set("B");
  await identity.init();
  assert.equal(user().orgs[0].code, "B");
  assert.equal(identity.orgs()[0].code, "B");
  assert.equal(identity.userOwnedOrgs()[0].code, "B");
});

it("does not publish a stale tree after a newer refresh", async () => {
  const { identity, logs, writes, set } = identityFixture();
  const late = Promise.withResolvers();
  set("A", late.promise);
  const earlier = identity.init();
  await new Promise(resolve => setImmediate(resolve));
  assert.ok(logs.includes("orgsCache"));
  set("B");
  await identity.init(true);
  late.resolve({ data: { orgsCache: [{ code: "A" }] } });
  await earlier;
  assert.equal(identity.orgs()[0].code, "B");
  assert.equal(identity.userOwnedOrgs()[0].code, "B");
  assert.equal(writes.some(data => data.orgsCache?.[0]?.code === "A"), false);
});

for (const timing of ["published", "in flight", "unrelated", "absent", "failed"]) {
  it("refreshes the saved organization and members when the notification is " + timing, async () => {
    const { identity, logs, set, writes } = identityFixture();
    const saved = { id: "o", code: "A", name: "New" };
    const reply = org => ({ data: { orgsCache: [org] } });
    const late = Promise.withResolvers();
    const previous = { ...saved, name: "Old" };
    set("A", Promise.resolve(reply(previous)));
    await identity.init();
    logs.length = 0;
    set("A", late.promise);
    const notification = timing === "absent" ? undefined : identity.refreshAfterOrgSave();
    await new Promise(resolve => setImmediate(resolve));
    if (timing === "published" || timing === "unrelated") {
      late.resolve(reply(timing === "published" ? saved : { ...saved, id: "other" }));
      await notification;
    }
    set("A", Promise.resolve(reply(saved)));
    const refresh = identity.refreshAfterOrgSave(saved);
    if (timing === "failed") {
      late.reject(new Error("offline"));
      await assert.rejects(notification, /offline/);
    } else {
      late.resolve(reply(saved));
      await notification;
    }
    await refresh;
    const expected = ["unrelated", "failed"].includes(timing) ? 2 : 1;
    for (const key of ["force", "orgsCache", "usersCache"]) assert.equal(logs.filter(x => x === key).length, expected);
    assert.deepEqual(identity.orgs(), [saved]);
    assert.equal(writes.at(-1).usersCache[0].code, "A");
  });
}
