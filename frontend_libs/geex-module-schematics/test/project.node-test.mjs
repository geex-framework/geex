import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { test } from "node:test";
import { project } from "../bin/project.mjs";
import { checkModules } from "../bin/modules.mjs";
import { checkGraphql, ready } from "../bin/graphql.mjs";
import { createServer } from "node:http";

const cli = fileURLToPath(new URL("../bin/geex.mjs", import.meta.url));

function fixture(t) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "geex project "));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const admin = path.join(root, "client/admin/ClientApp");
  function save(file, text) {
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.writeFileSync(file, text);
  }
  for (const type of ["Server", "Tests"]) save(path.join(root, "server", "Demo." + type, "Demo." + type + ".csproj"), "");
  save(path.join(admin, "package.json"), JSON.stringify({ dependencies: { "@geexcode/geex-angular": "11.0.0" } }));
  save(path.join(admin, "node_modules/@geexcode/geex-angular/package.json"), '{"version":"11.0.0"}');
  const run = (...args) => {
    const result = spawnSync(process.execPath, [cli, ...args, "--json"], {
      cwd: admin, encoding: "utf8", env: { ...process.env, GeexCoreModuleOptions__ConnectionString: "" },
    });
    return { code: result.status, ...JSON.parse(result.stdout) };
  };
  return { root, admin, save, run };
}

test("init, dev and test discover the same host and preview without launching processes", t => {
  const { root, admin, run } = fixture(t);
  assert.equal(project(admin).root, root);
  for (const command of ["init", "dev", "test"]) {
    const result = run(command, "--dry-run");
    assert.equal(result.code, 0);
    assert.equal(result.dryRun, true);
    assert.ok(result.checks.some(x => x.message.includes(command === "test" ? "Demo.Tests" : "Demo.Server")));
  }
  assert.equal(run("check", "--force").code, 2);
  assert.equal(run("test").code, 1);
  assert.equal(run("check").ok, false);
});

test("check distinguishes missing packages, unsupported template, missing source and incomplete registration", t => {
  const { admin, save } = fixture(t);
  const host = project(admin);
  const inspect = () => {
    const result = [];
    checkModules(host, (id, ok, message) => { if (!ok) result.push({ id, message }); });
    return result;
  };
  assert.deepEqual(inspect(), []);
  host.manifest.dependencies["@geexcode/geex-extensions-identity"] = "11.0.0";
  assert.equal(inspect()[0].id, "package.@geexcode/geex-extensions-identity");
  delete host.manifest.dependencies["@geexcode/geex-extensions-identity"];
  const modules = path.join(admin, ".geex/modules.json");
  const source = path.join(admin, "src/app/modules/module-registry.ts");
  const registry = "export const installedModules = {};";
  const settings = template => save(modules, JSON.stringify({ modules: { identity: { path: "src/app/modules/identity", template } } }));
  save(source, registry);
  settings("blank");
  assert.match(inspect()[0].message, /template/);
  settings("identity");
  assert.match(inspect()[0].message, /source path/);
  save(path.join(admin, "src/app/modules/identity/index.ts"), "");
  assert.match(inspect()[0].message, /module-registry/);
  assert.equal(fs.readFileSync(source, "utf8"), registry);
});

test("check preserves local SDL, compares without writing and regenerates only on request", async t => {
  const { admin, save } = fixture(t);
  const cwd = process.cwd();
  const out = path.join(admin, "client.gql.ts");
  const schema = path.join(admin, "api.graphql");
  save(schema, "type Query { name: String }");
  save(out, "stale");
  save(path.join(admin, "node_modules/@graphql-codegen/cli/index.js"), `
    const fs = require("node:fs");
    exports.loadCodegenConfig = () => ({ config: { schema: ["local.gql", "https://unused.invalid/graphql"] } });
    exports.generate = (config, write) => {
      const content = config.schema.join(";");
      if (write) fs.writeFileSync("client.gql.ts", content);
      return [{ filename: "client.gql.ts", content }];
    };
  `);
  const events = [];
  const check = async write => checkGraphql(admin, schema, write, (id, ok) => events.push([id, ok]));
  await check(false);
  assert.equal(fs.readFileSync(out, "utf8"), "stale");
  await check(true);
  assert.equal(fs.readFileSync(out, "utf8"), "local.gql;" + schema);
  await check(false);
  assert.deepEqual(events.map(x => x[1]), [false, true, true]);
  assert.equal(process.cwd(), cwd);
});

test("an HTTP success with GraphQL errors is not ready", async t => {
  let ok = false;
  const api = createServer((_request, response) => {
    response.end(JSON.stringify(ok ? { data: { __typename: "Query" } } : { errors: [{ message: "blocked" }] }));
  });
  await new Promise(resolve => api.listen(0, "127.0.0.1", resolve));
  t.after(() => api.close());
  const url = "http://127.0.0.1:" + api.address().port + "/graphql";
  assert.equal(await ready(url), false);
  ok = true;
  assert.equal(await ready(url), true);
});
