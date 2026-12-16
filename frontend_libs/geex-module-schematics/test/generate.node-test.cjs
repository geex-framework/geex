const assert = require("node:assert/strict");
const { test } = require("node:test");
const path = require("node:path");
const fs = require("node:fs");
const { Tree } = require("@angular-devkit/schematics");
const { SchematicTestRunner } = require("@angular-devkit/schematics/testing");
const ts = require("typescript");

const runner = new SchematicTestRunner("geex", path.resolve(__dirname, "../src/collection.json"));
const root = "client/admin/ClientApp/src/app/modules";
const server = "server/modules/Acme.Inventory/Acme.Inventory.Core";
const name = { name: "Name", label: "名称", type: "string", create: "required", edit: "required", list: true, filter: true };
const amount = { name: "Amount", label: "金额", type: "decimal", create: "optional", edit: "clearable", list: true, filter: true };
const spec = { project: "Acme", module: "Inventory", entity: "Product", title: "产品", fields: [name] };

function host() {
  const tree = Tree.empty();
  tree.create("server/Acme.Core/Acme.Core.csproj", '<Project><ItemGroup><PackageReference Include="Geex.Common" Version="11.0.0" /></ItemGroup></Project>');
  tree.create("server/Acme.Core/Core.Module.cs", "[DependsOn(typeof(GeexCommonModule))]\npublic class CoreModule {}");
  tree.create(`${root}/module-registry.ts`, `import * as identity from "./identity";
export const installedModules = { identity } as const;
export const authenticatedModuleChildren = [];
export const defaultMenus = [{ i18n: "Common.menu.systemModules", children: [] }];
function pickModuleI18n(locale) { return { Identity: identity.i18n[locale] }; }`);
  tree.create("contract.json", JSON.stringify(spec));
  return tree;
}

function run(tree, input = spec) {
  tree.overwrite("contract.json", JSON.stringify(input));
  return runner.runSchematic("generate", { contract: "contract.json" }, tree);
}

test("installs a single business menu, protected children, operations and the host module", async () => {
  const tree = await run(host());
  assert.match(tree.readText("server/Acme.Core/Core.Module.cs"), /typeof\(global::Acme.Inventory.Core.InventoryModule\)/);
  assert.match(tree.readText(`${server}/Acme.Inventory.Core.csproj`), /Geex.Common" Version="11.0.0"/);
  const registry = tree.readText(`${root}/module-registry.ts`);
  assert.equal(registry.match(/inventory\.menuContribution/g).length, 1);
  assert.match(registry, /Inventory: inventory.i18n\[locale\]/);
  assert.match(tree.readText(`${root}/inventory/inventory.routes.ts`), /requireAccess\(AppPermission.inventory_mutation_editProduct\)/);
  for (const lang of ["zh-CN", "en-US"]) {
    const labels = tree.readText(root + "/inventory/i18n/" + lang + ".ts");
    assert.match(labels, /inventory_query_product:/);
    assert.match(labels, /inventory_mutation_createProduct:/);
    assert.match(labels, /inventory_mutation_editProduct:/);
  }
  const mutation = tree.readText(`${server}/Gql/Product.Mutation.cs`);
  assert.match(mutation, /Authorize\(InventoryPermission.Edit\)/);
  const edit = tree.readText(`${root}/inventory/pages/edit.page.ts`);
  assert.match(edit, /EditPageLayoutComponent/);
  assert.ok(edit.includes("params.id ? this.labels.editTitle : this.labels.createTitle"));
  const markup = tree.readText(root + "/inventory/pages/edit.page.html");
  assert.match(edit, /this\.title\.set\(item\.name \|\| item\.id\)/);
  assert.ok(markup.includes('<edit-page-layout [title]="entity ? labels.editTitle : labels.createTitle"'));
  assert.ok(markup.includes('[recordName]="entity ? title() : null"'));
  assert.match(markup, /\(save\)="submit\(\)"/);
  assert.doesNotMatch(markup, /<nz-card|nzLayout="vertical"/);
  assert.ok(edit.includes("Validators.pattern(/\\S/)"));
  for (const file of tree.files.filter(file => file.endsWith(".ts"))) {
    const result = ts.transpileModule(tree.readText(file), { reportDiagnostics: true });
    assert.deepEqual(result.diagnostics, [], file);
  }
});

test("aligns generated identifiers, quantities and flags without changing their displayed values", async () => {
  const quantity = { ...amount, name: "Quantity", type: "int" };
  const active = { ...name, name: "Active", type: "bool" };
  const tree = await run(host(), { ...spec, fields: [name, amount, quantity, active] });
  const list = tree.readText(root + "/inventory/pages/list.page.ts");
  assert.match(list, /index: "name" }/);
  assert.match(list, /index: "amount", className: "text-right" }/);
  assert.match(list, /index: "quantity", className: "text-right" }/);
  assert.match(list, /index: "active", className: "text-center" }/);
});

test("appending fields preserves business code and synchronizes query, display, clear and create-only inputs", async () => {
  const tree = await run(host());
  const entity = `${server}/Entities/Product.cs`;
  tree.overwrite(entity, tree.readText(entity).replace("uow.Attach(this);", "CheckStock();\n        uow.Attach(this);"));
  const extended = { ...spec, fields: [name, amount, { ...name, name: "Sku", edit: "omit" }] };
  const result = await run(tree, extended);
  const read = file => result.readText(`${root}/inventory/${file}`);
  assert.match(result.readText(entity), /CheckStock\(\);/);
  assert.match(result.readText(entity), /if \(request.Amount.HasValue\) Amount = request.Amount.Value;/);
  assert.match(result.readText(`${server}/Gql/Product.Query.cs`), /request.Amount.HasValue/);
  const edit = result.readText(`${server}/Abstractions/Requests/EditProduct.Request.cs`);
  assert.match(edit, /Optional<decimal\?> Amount/);
  assert.doesNotMatch(edit, /Sku/);
  assert.match(read("graphql/operations.gql"), /\n  amount\n/);
  assert.match(read("pages/list.page.ts"), /index: "amount"/);
  assert.match(read("pages/edit.page.ts"), /amount: value.amount \?\? null/);
  assert.match(read("i18n/zh-CN.ts"), /金额/);
  const again = await run(result, extended);
  for (const file of result.files) assert.equal(again.readText(file), result.readText(file), file);
});

test("reports a conflict in a later file without partially updating the server", async () => {
  const tree = await run(host());
  const html = `${root}/inventory/pages/edit.page.html`;
  tree.overwrite(html, tree.readText(html).replace("nz-input", "custom-input"));
  await assert.rejects(run(tree, { ...spec, fields: [name, amount] }), /edit\.page\.html.*controls/);
  assert.doesNotMatch(tree.readText(`${server}/Entities/Product.cs`), /Amount/);
  assert.match(tree.readText(html), /custom-input/);
  await assert.rejects(run(tree, { ...spec, fields: [{ ...name, edit: "clearable" }] }), /Only append/);
});

test("rejects invalid names, missing semantics and duplicate fields before registration", async () => {
  for (const input of [{ module: "../Bad" }, { fields: [name, name] }, { fields: [{ ...name, edit: null }] },
    { fields: [{ ...name, name: "Revision" }] }, { fields: [{ ...name, type: "float" }] }]) {
    const tree = host();
    await assert.rejects(run(tree, { ...spec, ...input }));
    assert.doesNotMatch(tree.readText("server/Acme.Core/Core.Module.cs"), /Inventory/);
  }
});

test("rejects generated name collisions before writing and allows contextual TypeScript names", async () => {
  for (const [input, conflict] of [
    [{ module: "Default" }, /Default.*default/],
    [{ entity: "Class" }, /Class.*class/],
    [{ entity: "Edit" }, /Edit.*member/],
    [{ fields: [{ ...name, name: "Pi" }] }, /Pi.*pagination/],
    [{ fields: [{ ...name, name: "Ps" }] }, /Ps.*pagination/],
  ]) {
    const tree = host();
    const sources = () => {
      const result = {};
      tree.visit(file => { if (file !== "/contract.json") result[file] = tree.readText(file); });
      return result;
    };
    const previous = sources();
    await assert.rejects(run(tree, { ...spec, ...input }), conflict);
    assert.deepEqual(sources(), previous);
    assert.doesNotMatch(tree.readText("server/Acme.Core/Core.Module.cs"), /Inventory/);
  }
  const result = await run(host(), { ...spec, entity: "Type", fields: [name, { ...amount, name: "Pi", filter: false }] });
  assert.match(result.readText(`${root}/inventory/pages/list.page.ts`), /index: "pi"/);
});

test("extension page editors share the generated layout and preserve their actions", () => {
  const dir = path.resolve(__dirname, "../files/extensions");
  const pages = fs.readdirSync(dir, { recursive: true }).map(file => file.replaceAll("\\", "/"))
    .filter(file => file.includes("/pages/") && file.endsWith("edit.page.html"));
  assert.ok(pages.includes("settings/pages/setting-edit.page.html"));
  for (const file of pages) {
    const template = fs.readFileSync(path.join(dir, file), "utf8");
    assert.match(template, /<edit-page-layout\b/, file);
    assert.match(template, /\(back\)=/, file);
    assert.match(template, /\(save\)=/, file);
    if (file.startsWith("approval-flows/")) assert.match(template, /\[fixedActions\]="true"/, file);
    if (file.startsWith("settings/")) assert.match(template, /<button editActions\b[^>]*\(click\)="resetValue\(\)"/, file);
  }
});

test("checks actual generated business bindings even when both permission names still occur", async t => {
  const { checkModules } = await import("../bin/modules.mjs");
  const tree = await run(host());
  const dir = fs.mkdtempSync(path.join(require("node:os").tmpdir(), "geex-business-"));
  t.after(() => fs.rmSync(dir, { force: true, recursive: true }));
  for (const relative of tree.files) {
    const target = path.join(dir, relative);
    fs.mkdirSync(path.dirname(target), { recursive: true });
    fs.writeFileSync(target, tree.read(relative));
  }
  const admin = path.join(dir, "client/admin/ClientApp");
  const inspect = () => {
    const checks = [];
    checkModules({ root: dir, admin, manifest: {} }, (id, ok, message) => {
      if (id === "business.inventory") checks.push({ ok, message });
    });
    assert.equal(checks.length, 1);
    return checks[0];
  };
  assert.equal(inspect().ok, true, inspect().message);
  const module = root + "/inventory/";
  const key = "inventory_mutation_createProduct";
  for (const [file, old, wrong, expected] of [
    [root + "/module-registry.ts", 'from "./inventory"', 'from "./other"', /registry/],
    [root + "/module-registry.ts", "m.inventoryRoutes", "m.otherRoutes", /loadChildren/],
    [module + "inventory.routes.ts", key, "inventory_mutation_editProduct", /route/],
    [module + "inventory.routes.ts", "canDeactivate: [canLeaveGeexEdit]", "canDeactivate: []", /guard/],
    [module + "index.ts", 'link: "/inventory"', 'link: "/other"', /menu/],
    [module + "i18n/en-US.ts", key, key + "_obsolete", /en-US/],
    [module + "graphql/operations.gql", "skip: $skip, take: $take", "skip: $take, take: $skip", /skip/],
    [module + "graphql/operations.gql", "createProduct(request:", "editProduct(request:", /createProduct/],
    [server + "/Inventory.Permission.cs", "mutation_createProduct", "mutation_editProduct", /Permission.Create/],
    [server + "/Gql/Product.Mutation.cs", "InventoryPermission.Edit", "InventoryPermission.Create", /EditProduct/],
    [server + "/Gql/Product.Query.cs", "ProductById(default!)", "Product(default!)", /ProductById/],
    ["server/Acme.Core/Core.Module.cs", "InventoryModule", "OtherModule", /DependsOn/],
    ["server/Acme.Core/Acme.Core.csproj", "Acme.Inventory.Core.csproj", "Missing.csproj", /ProjectReference/],
  ]) {
    const target = path.join(dir, file);
    const source = fs.readFileSync(target, "utf8");
    assert.ok(source.includes(old), file + " / " + old);
    const comment = file.endsWith(".gql") ? "# " + old : file.endsWith(".csproj") ? "<!--" + old + "-->" : "// " + old;
    fs.writeFileSync(target, source.replace(old, wrong) + "\n" + comment);
    const problem = inspect();
    assert.equal(problem.ok, false, file + " / " + old);
    assert.match(problem.message, expected);
    fs.writeFileSync(target, source);
  }
});

test("Page and optional nullable values use distinct query, draft and form bindings", async () => {
  const tree = await run(host(), {
    ...spec, entity: "Page", fields: [name, { ...name, name: "Comment", create: "optional", filter: false }],
  });
  const pages = root + "/inventory/pages/";
  const list = tree.readText(pages + "list.page.ts");
  assert.match(list, /page as listQuery/);
  assert.match(list, /query: listQuery/);
  assert.match(list, /this.tabs.open\(/);
  const edit = tree.readText(pages + "edit.page.ts");
  assert.match(edit, /this.draft.save\(/);
  assert.match(edit, /changedFields\(editable\(original\), editable\(value\)\)/);
  assert.match(edit, /item\?\.comment != null \? \[Validators.required/);
  assert.match(tree.readText(pages + "edit.page.html"), /nzRequired\]="entity\?\.comment != null"/);
});
