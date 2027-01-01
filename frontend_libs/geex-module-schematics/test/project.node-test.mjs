import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { test } from "node:test";
import { project } from "../bin/project.mjs";
import { registeredSource } from "../src/add-module/index.js";
import { obsoleteFiles } from "../bin/migrations.mjs";
import { checkModules } from "../bin/modules.mjs";
import { checkGraphql, ready } from "../bin/graphql.mjs";
import { createServer } from "node:http";
import { createRequire } from "node:module";

const require = createRequire(import.meta.url);
const { HostTree } = require("@angular-devkit/schematics");
const { SchematicTestRunner } = require("@angular-devkit/schematics/testing");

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

test("init creates a lock for a downloaded project and freezes an existing one", t => {
  const { root, admin, save, run } = fixture(t);
  const install = () => run("init", "--dry-run").checks.find(check => check.id === "install").message;
  assert.match(install(), /install --no-frozen-lockfile/);
  save(path.join(root, "pnpm-lock.yaml"), "lockfileVersion: '9.0'");
  assert.match(install(), /install --frozen-lockfile/);
  assert.ok(!run("init", "--dry-run").checks.some(check => check.id === "workspace.build"));
  save(path.join(admin, "package.json"), JSON.stringify({ dependencies: { "@geexcode/geex-angular": "workspace:*" } }));
  assert.ok(run("init", "--dry-run").checks.some(check => check.id === "workspace.build"));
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
  settings("unknown");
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
    exports.CodegenContext = class { constructor({config}) { Object.assign(this, config); } };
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

const registryFile = "src/app/modules/module-registry.ts";
const emptyRegistry = [
  "export const installedModules = {} as const;",
  "export const authenticatedModuleChildren = [];",
  'export const defaultMenus = [{ i18n: "Common.menu.systemConfig", children: [] }];',
  "function pickModuleI18n(locale) { return {}; }",
].join("\n");
const schematics = () => new SchematicTestRunner("geex-module-schematics", fileURLToPath(new URL("../src/collection.json", import.meta.url)));

for (const [name, template, route, locale] of [
  ["starred", "favorites", null, "Favorites"],
  ["authentication", "authentication", "authentication", "Authentication"],
  ["signin", "authentication", "authentication", "Authentication"],
  ["people", "identity", "identity", "Identity"],
]) {
  test(`add, sync and check share the ${template} contract for ${name} at a custom path`, async t => {
    const { admin, save } = fixture(t);
    const runner = schematics();
    let tree = new HostTree();
    tree.create(registryFile, emptyRegistry);
    tree.create("package.json", fs.readFileSync(path.join(admin, "package.json"), "utf8"));
    const root = "src/app/plugins";
    const base = root + "/" + name;
    tree = await runner.runSchematic("add-module", { name, template, path: root }, tree);
    const registered = tree.readText(registryFile);
    assert.ok(registered.includes(locale + ": " + name + ".i18n[locale]"));
    assert.equal(JSON.parse(tree.readText(".geex/modules.json")).modules[name].template, template);
    assert.equal(registered.includes(name + ".menuContribution"), template === "identity");
    assert.equal(registered.includes("authenticationLoadChildren"), template === "authentication");
    if (route) {
      assert.ok(registered.includes(`import("../plugins/${name}/${route}.routes").then(m => m.${route}Routes)`));
      if (template === "identity") assert.match(registered, /path: "identity"/);
      tree.delete(base + "/" + route + ".routes.ts");
    } else assert.doesNotMatch(registered, /loadChildren|menuContribution/);
    tree.delete(base + "/i18n/en-US.ts");
    tree.overwrite(registryFile, emptyRegistry);
    tree = await runner.runSchematic("sync-module", { name }, tree);
    assert.equal(tree.readText(registryFile), registered);
    assert.ok(tree.exists(base + "/i18n/en-US.ts"));
    if (route) assert.ok(tree.exists(base + "/" + route + ".routes.ts"));
    for (const file of tree.files) {
      if (file.endsWith("/index.ts") || file.endsWith(".routes.ts") || file.endsWith(".json") || file.endsWith("module-registry.ts"))
        save(path.join(admin, file), tree.readText(file));
    }
    const packages = JSON.parse(tree.readText("package.json"));
    const extension = "@geexcode/geex-extensions-" + template;
    assert.equal(packages.dependencies[extension], "11.0.0");
    for (const dependency of Object.keys(packages.dependencies))
      save(path.join(admin, "node_modules", dependency, "package.json"), '{"version":"11.0.0"}');
    const failures = () => {
      const errors = [];
      checkModules(project(admin), (id, ok, message) => { if (!ok) errors.push([id, message]); });
      return errors;
    };
    assert.deepEqual(failures(), []);
    delete packages.dependencies[extension];
    const lock = path.join(project(admin).root, "pnpm-lock.yaml");
    save(lock, "lockfileVersion: '9.0'");
    save(path.join(admin, "package.json"), JSON.stringify(packages));
    const advice = failures().find(([id]) => id === "package." + extension)?.[1];
    assert.ok(advice?.includes("pnpm exec geex sync " + name + " in client/admin/ClientApp"), advice);
    assert.match(advice, /pnpm install --no-frozen-lockfile.*root.*pnpm exec geex check in client\/admin\/ClientApp/);
    assert.doesNotMatch(advice, /geex init/);
    tree.overwrite("package.json", JSON.stringify(packages));
    tree = await runner.runSchematic("sync-module", { name }, tree);
    save(path.join(admin, "package.json"), tree.readText("package.json"));
    assert.equal(fs.readFileSync(lock, "utf8"), "lockfileVersion: '9.0'");
    assert.deepEqual(failures(), []);
    if (route) {
      save(path.join(admin, registryFile), registered.replace(route + "Routes", "wrongRoutes"));
      assert.ok(failures().some(([id]) => id === "module." + name));
    }
  });
}

test("authentication protects an existing host loader and rejects unknown overlay templates", async () => {
  const tree = new HostTree();
  tree.create(registryFile, emptyRegistry + "\nexport const authenticationLoadChildren = () => import('./custom');");
  const runner = schematics();
  await assert.rejects(runner.runSchematic("add-module", { name: "authentication" }, tree), /authenticationLoadChildren/);
  await assert.rejects(runner.runSchematic("add-module", { name: "login", template: "invalid" }, tree), /Unknown template/);
  assert.ok(!tree.exists(".geex/modules.json"));
  assert.ok(!tree.exists("src/app/modules/authentication/index.ts"));
});

test("check resolves a custom module by name and its installed template independently", t => {
  const { admin, save } = fixture(t);
  const registration = registeredSource(emptyRegistry, { name: "custom-module" });
  const base = "src/app/modules/custom-module";
  const file = path.join(admin, "src/app/modules/module-registry.ts");
  save(path.join(admin, ".geex/modules.json"), JSON.stringify({
    modules: { "custom-module": { path: base, template: "approval-flows" } },
  }));
  save(path.join(admin, base, "index.ts"), "export const i18n = {}; export const menuContribution = [];");
  save(path.join(admin, base, "custom-module.routes.ts"), "export const customModuleRoutes = [];");
  const check = registry => {
    save(file, registry);
    const result = [];
    checkModules(project(admin), (id, ok) => { if (id === "module.custom-module") result.push(ok); });
    assert.equal(fs.readFileSync(file, "utf8"), registry);
    return result;
  };
  assert.deepEqual(check(registration), [true]);
  for (const entry of ["./custom-module", "./custom-module/custom-module.routes", "customModuleRoutes",
    "customModule.menuContribution", "customModule.i18n[locale]"]) {
    assert.ok(registration.includes(entry));
    assert.deepEqual(check(registration.replace(entry, "wrong")), [false], entry);
  }
});

const oldTenant = `mutation checkTenant($code: String!) {
  checkTenant(code: $code) {
    ...TenantBrief
  }
}`;
const oldBlob = `query blobObjects($filter: IBlobObjectFilterInput, $skip: Int = 0, $take: Int = 10) {
  blobObjects(filter: $filter, skip: $skip, take: $take) {
    items { id fileName fileSize md5 mimeType storageType url expireAt createdOn }
    pageInfo { hasPreviousPage hasNextPage }
    totalCount
  }
}

mutation createBlobObject($request: CreateBlobObjectRequest!) {
  createBlobObject(request: $request) { id fileName fileSize md5 mimeType storageType url expireAt createdOn }
}

mutation deleteBlobObject($request: DeleteBlobObjectRequest!) {
  deleteBlobObject(request: $request)
}`;
const tenantSource = "src/app/shared/graphql/mutations.gql";
const blobSource = "src/app/modules/blob-storage/graphql/operations.gql";

function migrationFixture(t) {
  const { admin, save, run } = fixture(t);
  const file = relative => path.join(admin, relative);
  const put = (relative, text) => save(file(relative), text);
  const generated = "src/app/current.gql.ts";
  put(generated, "stale");
  put("node_modules/@graphql-codegen/cli/index.js", `
    const fs = require("node:fs");
    exports.loadCodegenConfig = () => ({ config: {
      schema: ['https://unused.invalid/graphql'], generates: {src: {preset:'near-operation-file', presetConfig:{extension:'.gql.ts'}}}
    } });
    exports.CodegenContext = class { async loadDocuments() {
      return ['${tenantSource}', '${blobSource}'].filter(f => fs.existsSync(f)).map(location => ({ location }));
    } };
    exports.generate = async ctx => {
      const docs = await ctx.loadDocuments();
      if (docs.some(doc => fs.readFileSync(doc.location,'utf8').includes('TenantBrief'))) throw new Error("incompatible documents");
      if (fs.existsSync("invalid")) throw new Error("invalid schema");
      if (fs.existsSync("edit")) fs.appendFileSync('${tenantSource}', '\\n# edited while generating');
      return [{filename:'${generated}', content:'current'}];
    };
  `);
  put("api.graphql", "type Query { id: ID }");
  return { file, put, generated, check: (...args) => run("check", "--schema", "api.graphql", ...args) };
}

test("route singleton migration detects route data only and never deletes TypeScript", t => {
  const { put, file, check, generated } = migrationFixture(t);
  put(generated, "current");
  const route = "src/app/orders.routes.ts";
  const legacy = [
    'import type { Routes } from "@angular/router";',
    'const legacy = { "singleton": true } as const;',
    'const data = { ...legacy };',
    'export const routes: Routes = [{ path: "orders", children: [{ path: "", data, component: Orders }] }];',
  ].join("\n");
  put(route, legacy);
  put("src/app/settings.ts", 'const nonRoute = { data: { singleton: true } }; // data: { singleton: true }');
  put("src/app/preferences.routes.ts", 'const metadata = { singleton: true }; export const routes = [{ path: "prefs", data: { tab: { reuse: "path" } } }];');
  put("src/app/profile.ts", 'provideRouter([{ path: "profile", data: { singleton: false }, loadComponent: load }]);');
  for (const args of [[], ["--write", "--remove-obsolete"]]) {
    const result = check(...args);
    const warnings = result.checks.filter(x => x.id === "migration.obsolete");
    assert.equal(result.code, 1);
    assert.equal(warnings.length, 2);
    assert.ok(warnings.every(item => /singleton.*tab.*reuse.*path/.test(item.message)));
    assert.ok(warnings.some(item => item.message.includes(route)));
    assert.equal(fs.readFileSync(file(route), "utf8"), legacy);
  }
});

test("tab icon migration reports retired route icons while preserving custom page files", t => {
  const { put, file, check, generated } = migrationFixture(t);
  put(generated, "current");
  const route = "src/app/orders.routes.ts";
  const source = [
    'const defaults = { pageIcon: false };',
    'export const routes = [{path: "edit", component: Edit, data: {...defaults}}];',
  ].join("\n");
  put(route, source);
  const settings = "src/app/settings.routes.ts";
  const edit = 'const edit = { component: Edit, data: { pageIcon: "edit" } };';
  put(settings, edit + '\nexport const routes = [{ path: "edit/:name", ...edit }];');
  put("src/app/override.routes.ts", edit + '\nexport const routes = [{ path: "edit", ...edit, data: { suffixIcon: "star" } }];');
  put("src/app/chart.ts", 'const data = { pageIcon: "edit" };');
  put("src/app/profile.routes.ts", 'export const routes = [{ path: "me", data: { prefixIcon: "user", suffixIcon: false } }];');
  const result = check("--write", "--remove-obsolete");
  const warnings = result.checks.filter(x => x.id === "migration.obsolete");
  assert.equal(result.code, 1);
  assert.equal(warnings.length, 2);
  assert.ok(warnings.some(x => x.message.includes(route)));
  assert.ok(warnings.some(x => x.message.includes(settings)));
  assert.ok(warnings.every(x => /pageIcon.*prefixIcon.*suffixIcon/.test(x.message)));
  assert.equal(fs.readFileSync(file(route), "utf8"), source);
});

test("Elasticsearch migration advises on implicit registration without changing configuration or blocking check", t => {
  const { put, file, check, generated } = migrationFixture(t);
  put(generated, "current");
  const server = "../../../server/Demo.Server/";
  const base = server + "appsettings.json";
  const original = '{ // configured by the host\n "Logging": { "Elasticsearch": { "TemplateName": "logs", "Password": "do-not-print", }, }, }';
  put(base, original);
  put(server + "appsettings.Test.json", '{"logging":{"elasticsearch":{"AutoRegisterTemplate":true}}}');
  const result = check("--write", "--remove-obsolete");
  assert.equal(result.code, 0);
  const advice = result.checks.filter(x => x.id === "migration.logging");
  assert.equal(advice.length, 1);
  assert.equal(advice[0].level, "warning");
  assert.match(advice[0].message, /appsettings\.json.*AutoRegisterTemplate.*false/);
  assert.doesNotMatch(JSON.stringify(result), /do-not-print/);
  assert.equal(fs.readFileSync(file(base), "utf8"), original);
  for (const enabled of [false, true]) {
    put(base, JSON.stringify({ Logging: { Elasticsearch: { AutoRegisterTemplate: enabled } } }));
    put(server + "appsettings.Production.json", '{"Logging":{"Elasticsearch":{"TemplateName":"logs"}}}');
    assert.equal(check().checks.some(x => x.id === "migration.logging"), false);
  }
});

test("check reports legacy documents before loading GraphQL and keeps customized sources", t => {
  const { put, file, check, generated } = migrationFixture(t);
  put(tenantSource, oldTenant + "\n# customized");
  put(blobSource, oldBlob);
  for (const flags of [[], ["--write"], ["--write", "--remove-obsolete"]]) {
    const report = check(...flags);
    assert.equal(report.code, 1);
    const messages = report.checks.filter(x => x.id === "migration.obsolete").map(x => x.message).join("\n");
    assert.match(messages, /shared\/graphql\/mutations.gql.*TenantCheckResult/);
    assert.match(messages, /blob-storage\/graphql\/operations.gql.*deleteBlobObject\(ids/);
    assert.match(messages, /customized/);
    assert.ok(fs.existsSync(file(blobSource)));
    assert.equal(fs.readFileSync(file(tenantSource), "utf8"), oldTenant + "\n# customized");
    assert.equal(fs.readFileSync(file(generated), "utf8"), "stale");
  }
});

test("only explicit removal retires pristine unused sources after codegen succeeds", t => {
  const { put, file, check, generated } = migrationFixture(t);
  put(tenantSource, oldTenant.replaceAll("\n", "\r\n"));
  put(blobSource, oldBlob);
  assert.equal(check("--remove-obsolete").code, 2);
  assert.equal(check("--write").code, 1);
  assert.ok(fs.existsSync(file(tenantSource)));
  put("invalid", "");
  assert.equal(check("--write", "--remove-obsolete").code, 1);
  assert.ok(fs.existsSync(file(blobSource)));
  fs.unlinkSync(file("invalid"));
  const fixed = check("--write", "--remove-obsolete");
  assert.equal(fixed.code, 0, JSON.stringify(fixed.checks));
  assert.equal(fs.existsSync(file(tenantSource)), false);
  assert.equal(fs.existsSync(file(blobSource)), false);
  assert.equal(fs.readFileSync(file(generated), "utf8"), "current");
  assert.equal(check().code, 0);
});

test("migration preserves referenced files, edited clients and edits made during generation", t => {
  const { put, file, check, generated } = migrationFixture(t);
  put(tenantSource, oldTenant);
  put(tenantSource + ".ts", "// business edits");
  const migrate = () => check("--write", "--remove-obsolete");
  assert.match(JSON.stringify(migrate().checks), /mutations.gql.ts.*customized/);
  fs.unlinkSync(file(tenantSource + ".ts"));
  put("src/app/page.ts", 'export * from "./shared/graphql/mutations.gql";');
  assert.match(JSON.stringify(migrate().checks), /page.ts/);
  put("src/app/page.ts", "");
  put("edit", "");
  assert.equal(migrate().code, 1);
  assert.match(fs.readFileSync(file(tenantSource), "utf8"), /edited while generating/);
  assert.equal(fs.readFileSync(file(generated), "utf8"), "stale");
});

test("current operation signatures at historical paths stay owned by codegen", t => {
  const { put, file, check } = migrationFixture(t);
  const current = "mutation Check { checkTenant(code: \"x\") { code name isEnabled } }";
  put(tenantSource, current);
  put(blobSource, "mutation Delete { deleteBlobObject(ids: [\"x\"]) }");
  assert.equal(check("--write", "--remove-obsolete").code, 0);
  assert.equal(fs.readFileSync(file(tenantSource), "utf8"), current);
  assert.ok(fs.existsSync(file(blobSource)));
});

test("check follows the recorded installation path for both imports and the actual route source", t => {
  const { admin, save } = fixture(t);
  const base = "src/app/plugins/purchases";
  const file = path.join(admin, "src/app/modules/module-registry.ts");
  const route = path.join(admin, base, "purchases.routes.ts");
  const registry = [
    'import * as purchases from "../plugins/purchases";',
    "export const installedModules = { purchases } as const;",
    'export const authenticatedModuleChildren = [{ path: "purchases", loadChildren: () => import("../plugins/purchases/purchases.routes").then(m => m.purchasesRoutes) }];',
    "export const defaultMenus = [{ children: [...purchases.menuContribution] }];",
    "function pickModuleI18n(locale) { return { Purchases: purchases.i18n[locale] }; }",
  ].join("\n");
  save(path.join(admin, ".geex/modules.json"), JSON.stringify({ modules: { purchases: { path: base, template: "blank" } } }));
  save(path.join(admin, base, "index.ts"), "export const i18n = {}; export const menuContribution = [];");
  const check = source => {
    save(file, source);
    const result = [];
    checkModules(project(admin), (id, ok, message) => { if (id === "module.purchases") result.push({ ok, message }); });
    assert.equal(fs.readFileSync(file, "utf8"), source);
    assert.equal(result.length, 1);
    return result[0];
  };
  assert.match(check(registry).message, /purchases\.routes/);
  save(route, "export const purchasesRoutes = [];");
  assert.equal(check(registry).ok, true);
  assert.equal(check(registry.replace("../plugins/", "./")).ok, false);
  assert.equal(check(registry.replace('import("../plugins/', 'import("./')).ok, false);
  assert.equal(check(registry.replaceAll("../plugins/", "./")).ok, false);
});

test("check reports unowned operation clients and prevents partial writes", async t => {
  const { admin, save } = fixture(t);
  const dir = path.join(admin, "src");
  const generated = path.join(dir, "user.gql.ts");
  const orphan = path.join(dir, "old/removed.gql.ts");
  save(orphan, "obsolete");
  save(generated, "previous");
  save(path.join(dir, "handwritten.ts"), "keep");
  save(path.join(admin, "node_modules/@graphql-codegen/cli/index.js"), [
    "exports.loadCodegenConfig = () => ({config:{schema:['local.gql'],generates:{",
    "'src/':{preset:'near-operation-file',presetConfig:{extension:'.gql.ts'}}}}});",
    "exports.CodegenContext = class {};",
    "exports.generate = () => [{filename:'src/user.gql.ts',content:'current'}];",
  ].join("\n"));
  const reports = [];
  const run = write => checkGraphql(admin, undefined, write, (id, ok, message) => reports.push({ id, ok, message }));
  await run(false);
  await run(true);
  assert.equal(reports.length, 2);
  for (const result of reports) {
    assert.equal(result.ok, false);
    assert.match(result.message, /removed\.gql\.ts/);
  }
  assert.equal(fs.readFileSync(generated, "utf8"), "previous");
  assert.equal(fs.readFileSync(orphan, "utf8"), "obsolete");
  fs.unlinkSync(orphan);
  await run(true);
  assert.equal(reports.at(-1).ok, true);
  assert.equal(fs.readFileSync(generated, "utf8"), "current");
  assert.equal(fs.readFileSync(path.join(dir, "handwritten.ts"), "utf8"), "keep");
});

test("near-operation check uses loaded document paths and reports excluded sources and old GraphQL clients", async t => {
  const { admin, save } = fixture(t);
  const file = name => path.join(admin, "src/graphql", name);
  save(file("task.gql"), "query Task { id }");
  save(file("task.graphql"), "query DuplicateName { id }");
  save(file("old.gql"), "fragment Detail on Task { id }");
  save(file("schema.graphql"), "type Query { id: ID }");
  save(file(".generated/type.ts"), "legacy");
  save(file(".generated/current.ts"), "generated");
  save(file("task.gql.ts"), "stale");
  save(path.join(admin, "node_modules/@graphql-codegen/cli/index.js"), [
    "exports.loadCodegenConfig = () => ({config: {schema: ['src/graphql/schema.graphql'], generates: {",
    "  src: {preset: 'near-operation-file', presetConfig: {extension: '.gql.ts'}}}}});",
    "exports.CodegenContext = class { async loadDocuments() { return [{ location: 'src/graphql/task.gql' }]; } };",
    "exports.generate = async context => { await context.loadDocuments(); return [",
    "  {filename: 'src/graphql/task.gql.ts', content: 'new'}, {filename: 'src/graphql/.generated/current.ts', content: 'generated'}]; };",
  ].join("\n"));
  for (const write of [false, true]) {
    const reports = [];
    await checkGraphql(admin, undefined, write, (id, ok, message) => reports.push({ id, ok, message }));
    const msg = reports.map(x => x.message).join(" ");
    assert.match(msg, /task\.graphql/);
    assert.match(msg, /old\.gql/);
    assert.match(msg, /\.generated[/\\]type\.ts/);
    assert.doesNotMatch(msg, /schema\.graphql|current\.ts|task\.gql\b/);
    assert.equal(fs.readFileSync(file("task.gql.ts"), "utf8"), "stale");
  }
});

test("migration uses renamed modules, keeps UI review manual and ignores unrelated copies", t => {
  const { admin, save } = fixture(t);
  const put = (file, text) => save(path.join(admin, file), text);
  const base = "src/app/plugins/orders";
  put(".geex/modules.json", JSON.stringify({ modules: { orders: { template: "blob-storage", path: base } } }));
  put(base + "/graphql/operations.gql", oldBlob);
  put("src/app/modules/identity/widgets/org-tree/org-picker-level.ts", `export enum OrgPickerLevel {
  All = "All",
  Area = "Area",
  Project = "Project",
}`);
  put("src/app/local/operations.gql", oldBlob);
  const report = obsoleteFiles(admin);
  assert.equal(report.length, 3);
  assert.equal(report.find(x => x.relative.startsWith(base)).reason, "");
  assert.match(report.find(x => x.relative.includes("org-picker-level")).reason, /manual/);
  assert.match(report.find(x => x.relative.includes("local/")).reason, /unknown/);
});

test("migration reports retired UI independently of fingerprints and keeps the entire selection", t => {
  const { put, file, check, generated } = migrationFixture(t);
  const pages = [
    "src/app/modules/authentication/pages/lock.page.ts",
    "src/app/features/auth/pages/register-result.page.ts",
    "src/app/features/auth/pages/lock.page.ts",
    "src/app/plugins/account/pages/register-result.page.ts",
    "src/app/shared/resolvers/init-layout.resolver.ts",
  ];
  put(".geex/modules.json", JSON.stringify({ modules: { account: { template: "authentication", path: "src/app/plugins/account" } } }));
  const customized = "// project change\nexport class LockPage {}";
  for (const page of pages) put(page, customized);
  put("src/app/features/orders/pages/lock.page.ts", customized);
  put(tenantSource, oldTenant);
  for (const args of [[], ["--write", "--remove-obsolete"]]) {
    const result = check(...args);
    const reports = result.checks.filter(x => x.id === "migration.obsolete");
    assert.equal(result.code, 1);
    assert.equal(reports.length, pages.length + 1);
    for (const page of pages) {
      assert.ok(reports.some(item => item.message.includes(page) && /manual/.test(item.message)));
      assert.equal(fs.readFileSync(file(page), "utf8"), customized);
    }
    assert.equal(fs.readFileSync(file(tenantSource), "utf8"), oldTenant);
    assert.equal(fs.readFileSync(file(generated), "utf8"), "stale");
  }
});

test("migration recognizes pre-manifest Platform pages and excludes clients with current documents", t => {
  const { admin, save } = fixture(t);
  const put = (relative, text) => save(path.join(admin, relative), text);
  const page = "src/app/features/auth/pages/lock.page.ts";
  put(page, "// migrated project");
  put(blobSource, "mutation Remove($ids: [ID!]!) { deleteBlobObject(ids: $ids) }");
  put(blobSource + ".ts", "// regenerated");
  assert.deepEqual(obsoleteFiles(admin).map(x => x.relative), [page]);
});

test("migration checks aliases and the original generated client as a pair", t => {
  const { put, file, check } = migrationFixture(t);
  put(tenantSource, oldTenant);
  put(tenantSource + ".ts", "import * as Types from './schema.gql';\n\nimport { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';\nimport gql from 'graphql-tag';\nimport { TenantBrief } from './fragments.gql';\nexport type checkTenantVariables = Types.Exact<{\n  code: Types.Scalars['String']['input'];\n}>;\n\n\nexport type checkTenantResult = { __typename?: 'Mutation', checkTenant?: { __typename?: 'Tenant', code: string, name: string, isEnabled: boolean, id: string, createdOn: any } | null };\n\n\nexport const checkTenant = gql`\n    mutation checkTenant($code: String!) {\n  checkTenant(code: $code) {\n    ...TenantBrief\n  }\n}\n    ${TenantBrief}` as unknown as DocumentNode<checkTenantResult, checkTenantVariables>;");
  put("tsconfig.json", JSON.stringify({ compilerOptions: { baseUrl: ".", paths: {
    "@tenant": ["src/app/shared/graphql/mutations.gql.ts"],
  } } }));
  put("src/app/consumer.ts", 'const later = () => import("@tenant");');
  const rejected = check("--write", "--remove-obsolete");
  assert.equal(rejected.code, 1);
  assert.match(JSON.stringify(rejected.checks), /consumer.ts/);
  assert.ok(fs.existsSync(file(tenantSource + ".ts")));
  put("src/app/consumer.ts", "");
  const result = check("--write", "--remove-obsolete");
  assert.equal(result.code, 0, JSON.stringify(result.checks));
  assert.equal(result.checks.filter(x => x.id === "migration.removed").length, 2);
  assert.equal(fs.existsSync(file(tenantSource + ".ts")), false);
});

test("migration keeps all files when another generated client has no owner", t => {
  const { put, file, check, generated } = migrationFixture(t);
  put(tenantSource, oldTenant);
  put("src/unused.gql.ts", "// unrelated");
  const result = check("--write", "--remove-obsolete");
  assert.ok(result.checks.some(x => x.id === "graphql.unowned" && !x.ok));
  assert.equal(fs.readFileSync(file(generated), "utf8"), "stale");
  assert.equal(fs.readFileSync(file(tenantSource), "utf8"), oldTenant);
});

test("checkTenant uses the fragment type across files, including customized names", t => {
  const { admin, save } = fixture(t);
  const put = (file, text) => save(path.join(admin, file), text);
  put(tenantSource, oldTenant);
  put("src/tenant.gql", "fragment TenantBrief on TenantCheckResult { code name }");
  assert.deepEqual(obsoleteFiles(admin), []);
  put(tenantSource, oldTenant.replace("TenantBrief", "PublicDetails"));
  put("src/tenant.gql", "fragment PublicDetails on Tenant { name }");
  const [finding] = obsoleteFiles(admin);
  assert.equal(finding.relative, tenantSource);
  assert.match(finding.reason, /customized/);
});
