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
const existing = "type Query { health: String }";
const inventory = `
  type Query { product(request: QueryProductRequest, skip: Int, take: Int): ProductCollectionSegment productById(id: String!): Product }
  type Mutation { createProduct(request: CreateProductRequest!): Product! editProduct(request: EditProductRequest!): Product! }
  type Product { id: ID! name: String! revision: String! }
  type ProductCollectionSegment { totalCount: Int! items: [Product!] }
  input CreateProductRequest { name: String! }
  input EditProductRequest { id: String! revision: String! name: String }
  input QueryProductRequest { name: String }
`;
const payments = `
  schema { query: ReadRoot mutation: WriteRoot }
  type ReadRoot { payment(clientSn: String!): Payment }
  type WriteRoot { createPayment(request: CreatePaymentRequest!): Payment! }
  type Payment { id: ID! }
  input CreatePaymentRequest { clientSn: String! }
`;
const receipt = { ...spec, module: "Receivables", entity: "Payment" };

function inventorySchema(required = "name: String!") {
  return inventory.replace("CreateProductRequest { name: String!", "CreateProductRequest { " + required) + `
    scalar Decimal
    extend input CreateProductRequest { amount: Decimal active: Boolean quantity: Int title: String }
    extend input EditProductRequest { amount: Decimal active: Boolean quantity: Int title: String }
    extend input QueryProductRequest { amount: Decimal active: Boolean quantity: Int title: String code: String sku: String }
    extend type Product { amount: Float active: Boolean quantity: Int title: String sku: String code: String }
  `;
}

function host(required) {
  const tree = Tree.empty();
  tree.create("api.graphql", existing);
  tree.create("inventory.graphql", inventorySchema(required));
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

function run(tree, input = spec, schema = tree.exists(".geex/business/inventory.json") ? "inventory.graphql" : "api.graphql") {
  tree.overwrite("contract.json", JSON.stringify(input));
  return runner.runSchematic("generate", { contract: "contract.json", schema }, tree);
}

test("reports host root and input collisions together even without an SDK document, before any writes", async () => {
  const tree = host();
  tree.overwrite("api.graphql", payments);
  tree.overwrite("contract.json", JSON.stringify(receipt));
  const contents = () => {
    const entries = new Map();
    tree.visit(file => entries.set(file, tree.readText(file)));
    return entries;
  };
  const before = contents();
  await assert.rejects(run(tree, receipt), error => {
    for (const key of ["ReadRoot.payment", "WriteRoot.createPayment", "CreatePaymentRequest", "contract.json", "api.graphql"]) {
      assert.ok(error.message.includes(key), error.message);
    }
    return true;
  });
  assert.deepEqual(contents(), before);
  const renamed = await run(tree, { ...receipt, entity: "CustomerPayment" });
  assert.match(renamed.readText(root + "/receivables/graphql/operations.gql"), /query customerPayment\(/);
  const without = await run(host(), receipt);
  assert.match(without.readText(root + "/receivables/graphql/operations.gql"), /query payment\(/);
});

for (const [module, error] of [
  ["Dashboard", /route.*\/dashboard/i], ["QuickView", /route.*\/quick-view/i],
  ["Common", /i18n.*Common/], ["Metrics", /i18n.*Metrics/],
]) {
  test("reserves fixed host names before writing " + module, async () => {
    const tree = host();
    tree.create(root + "/../app.routes.ts", `export const routes: Routes = [
      { path: "", children: [{ path: "dashboard", redirectTo: "identity", pathMatch: "full" }, ...authenticatedModuleChildren] },
      { path: 'quick-view', loadComponent: show }, { path: "**", redirectTo: "exception" }
    ];`);
    tree.create(root + "/core/i18n/zh-CN/index.ts", "export default { Common: common, nested: { Orders: 1 } };");
    tree.create(root + "/core/i18n/en-US/index.ts", "export default { 'Metrics': metrics };");
    const input = { ...spec, module };
    tree.overwrite("contract.json", JSON.stringify(input));
    const before = tree.actions.length;
    await assert.rejects(run(tree, input), error);
    assert.equal(tree.actions.length, before);
    assert.equal(tree.getDir(".geex/business").subfiles.length, 0);
  });
}

test("a nested child path, a comment or a nested label does not reserve the host name", async () => {
  const tree = host();
  tree.create(root + "/../app.routes.ts", `export const routes = [
    // { path: "inventory" },
    { path: "assets", children: [{path: "inventory"}] }, { path: "inventory/report" }
  ];`);
  tree.create(root + "/core/i18n/zh-CN/index.ts", "export default { Common: { Inventory: 'Open' } };");
  const out = await run(tree);
  assert.match(out.readText(root + "/module-registry.ts"), /path: "inventory"/);
  assert.equal(out.exists(".geex/business/inventory.json"), true);
});

test("checks host type occupancy independently of field names and refuses an unreadable schema", async () => {
  for (const type of ["QueryProductRequest", "EditProductRequest", "CreateProductRequest", "Product", "ProductCollectionSegment"]) {
    const tree = host();
    tree.overwrite("api.graphql", existing + "\nscalar " + type);
    await assert.rejects(run(tree), new RegExp(type));
  }
  await assert.rejects(run(host(), spec, "missing.graphql"), /schema/i);
  for (const invalid of ["", "type Product { id: ID! }", "type Query {"]) {
    const tree = host();
    tree.overwrite("api.graphql", invalid);
    await assert.rejects(run(tree), /schema/i);
  }
  const tree = await run(host());
  await assert.rejects(run(tree, { ...spec, entity: "CreateProductRequest", module: "Catalog" }), /CreateProductRequest/);
});

test("append validates the actual operations before updating the manifest", async () => {
  const file = root + "/inventory/graphql/operations.gql";
  const extended = { ...spec, fields: [name, amount] };
  for (const corrupt of [
    source => source.replace("productById(id: $id)", "retiredById(id: $id)"),
    source => source.slice(0, source.indexOf("mutation editProduct")),
    source => source.replace("skip: $skip, take: $take", "skip: $take, take: $skip"),
    source => source.replace("totalCount", "retiredCount"),
  ]) {
    const tree = await run(host());
    tree.overwrite(file, corrupt(tree.readText(file)));
    tree.overwrite("contract.json", JSON.stringify(extended));
    const before = tree.files.map(name => [name, tree.readText(name)]);
    await assert.rejects(run(tree, extended), /operations.gql/);
    assert.deepEqual(tree.files.map(name => [name, tree.readText(name)]), before);
  }
  const tree = await run(host());
  tree.overwrite(file, tree.readText(file).replace("...ProductDetail", "...ProductDetail ...Custom"));
  tree.create(root + "/inventory/graphql/custom.gql", "fragment Custom on Product { code }");
  const next = await run(tree, extended);
  assert.match(next.readText(file), /...Custom/);
});

test("refuses to append when the supplied host predates the registered module, without changing any files", async () => {
  const tree = await run(host());
  const extended = { ...spec, fields: [name, amount] };
  tree.overwrite("contract.json", JSON.stringify(extended));
  const contents = () => tree.files.map(file => [file, tree.readText(file)]);
  const before = contents();
  await assert.rejects(run(tree, extended, "api.graphql"), error => {
    for (const key of ["api.graphql", "Inventory", "productById", "--schema"]) {
      assert.ok(error.message.includes(key), error.message);
    }
    return true;
  });
  assert.deepEqual(contents(), before);
  tree.overwrite("api.graphql", inventory);
  const next = await run(tree, extended, "api.graphql");
  assert.match(next.readText(root + "/inventory/graphql/operations.gql"), /amount/);
});

test("checks previous input shapes before appending fields without touching the registered module", async () => {
  const tree = await run(host());
  const extended = { ...spec, fields: [name, amount] };
  for (const [original, drift, field] of [
    ["input QueryProductRequest { name: String }", "scalar QueryProductRequest", "QueryProductRequest"],
    ["id: String! revision: String!", "id: String!", "EditProductRequest.revision"],
    ["id: String! revision: String!", "id: String! revision: String", "EditProductRequest.revision"],
    ["revision: String! name: String", "revision: String! name: Int", "EditProductRequest.name"],
    ["CreateProductRequest { name: String!", "CreateProductRequest { name: String", "CreateProductRequest.name"],
    ["QueryProductRequest { name: String", "QueryProductRequest { name: Boolean", "QueryProductRequest.name"],
    ["CreateProductRequest { name:", "CreateProductRequest { owner: String! name:", "CreateProductRequest.owner"],
  ]) {
    tree.overwrite("inventory.graphql", inventory.replace(original, drift));
    const state = ".geex/business/inventory.json";
    const before = tree.readText(state);
    await assert.rejects(run(tree, extended), error => error.message.includes(field) && error.message.includes("inventory.graphql"));
    assert.equal(tree.readText(state), before);
    assert.doesNotMatch(tree.readText(root + "/inventory/graphql/operations.gql"), /amount/);
  }
  tree.overwrite("inventory.graphql", inventory.replace("CreateProductRequest { name:", "CreateProductRequest { owner: String! = \"guest\" name:"));
  await run(tree, extended);
});

test("recognizes a registered generator contract on append and rejects a foreign owner under the same manifest", async () => {
  const tree = await run(host());
  tree.overwrite("inventory.graphql", inventory);
  const extended = { ...spec, fields: [name, amount] };
  const next = await run(tree, extended);
  assert.match(next.readText(root + "/inventory/graphql/operations.gql"), /amount/);
  tree.overwrite("inventory.graphql", inventory.replace("product(request: QueryProductRequest", "product(code: String"));
  await assert.rejects(run(tree, extended), /Query\.product/);
  tree.overwrite("inventory.graphql", inventory.replace(/type Mutation[^\n]+/, ""));
  await assert.rejects(run(tree, extended), /createProduct.*editProduct.*--schema/);
  tree.overwrite("inventory.graphql", inventory);
  tree.overwrite("server/Acme.Core/Core.Module.cs", "[DependsOn(typeof(GeexCommonModule))] public class CoreModule {}");
  await assert.rejects(run(tree, extended), /DependsOn/);
});

test("the distributed admin skill teaches the generated list and routed editor contracts", async () => {
  const tree = await run(host());
  const skill = path.resolve(__dirname, "../files/skills/geex-admin-pages");
  const patterns = fs.readFileSync(path.join(skill, "references/page-patterns.md"), "utf8");
  const guidance = fs.readFileSync(path.join(skill, "SKILL.md"), "utf8") + patterns;
  assert.doesNotMatch(guidance, /draft\.(save|pending)\(|\[saving\]=|调用 `refresh\(\)`/);
  for (const [file, bindings] of [
    ["list.page.html", ['(ngSubmit)="search()"', '(refresh)="refresh()"']],
    ["edit.page.html", ['[form]="entityForm"', '[saveAction]="save"', '(saved)="onSaved()"', '(ngSubmit)="editor.submit()"']],
    ["edit.page.ts", ["form.getChanges(editable)", "protected override readonly listPermission = AppPermission.inventory_query_product;"]],
  ]) {
    const generated = tree.readText(`${root}/inventory/pages/${file}`);
    for (const binding of bindings) {
      assert.ok(generated.includes(binding), `Missing in ${file}: ${binding}`);
      assert.ok(patterns.includes(binding), `Missing in page-patterns.md: ${binding}`);
    }
  }
});

test("keeps the framework dependency when a generated module is named GeexCommon", async () => {
  const tree = await run(host(), { ...spec, module: "GeexCommon" });
  const source = tree.readText("server/modules/Acme.GeexCommon/Acme.GeexCommon.Core/GeexCommon.Module.cs");
  assert.ok(source.includes("DependsOn(typeof(global::Geex.Common.GeexCommonModule))"));
});

test("GetRequest keeps the client field names when Hot Chocolate would strip Get", async t => {
  const tree = await run(host(), { ...spec, entity: "GetRequest", fields: [{ ...name, name: "Endpoint" }] });
  const query = tree.readText(`${server}/Gql/GetRequest.Query.cs`);
  const operations = tree.readText(`${root}/inventory/graphql/operations.gql`);
  for (const suffix of ["", "ById"]) {
    const field = "getRequest" + suffix;
    assert.ok(operations.includes(`\n  ${field}(`), field);
    assert.match(query, new RegExp(`\\[global::HotChocolate\\.GraphQLName\\("${field}"\\)\\]\\s+public \\S+ GetRequest${suffix}\\(`));
  }
  const { inspect } = await openGeneratedBusiness(t, tree);
  const check = inspect();
  assert.equal(check.ok, true, check.message);
});

test("keeps framework types distinct from business names in validation, mappings and mutations", async () => {
  for (const entity of ["BusinessException", "GqlConfig"]) {
    const tree = await run(host(), { ...spec, entity });
    for (const file of [`Entities/${entity}.cs`, `Gql/${entity}.Mutation.cs`]) {
      assert.ok(tree.readText(`${server}/${file}`).includes("new global::Geex.BusinessException(global::Geex.GeexExceptionType."), file);
    }
    assert.ok(tree.readText(`${server}/Entities/${entity}.Convention.cs`).includes(`global::Geex.GqlConfig.Object<${entity}>`));
  }
});

test("installs a single business menu, protected children, operations and the host module", async () => {
  const tree = await run(host());
  assert.match(tree.readText("server/Acme.Core/Core.Module.cs"), /typeof\(global::Acme.Inventory.Core.InventoryModule\)/);
  assert.match(tree.readText(`${server}/Gql/Product.Mutation.cs`),
    /GetById\(request\.Id\)\s*\?\? throw new global::Geex\.BusinessException\(global::Geex\.GeexExceptionType\.NotFound\)/);
  assert.match(tree.readText(`${server}/Acme.Inventory.Core.csproj`), /Geex.Common" Version="11.0.0"/);
  const registry = tree.readText(`${root}/module-registry.ts`);
  assert.equal(registry.match(/inventory\.menuContribution/g).length, 1);
  assert.match(registry, /Inventory: inventory.i18n\[locale\]/);
  for (const lang of ["zh-CN", "en-US"]) {
    const labels = tree.readText(root + "/inventory/i18n/" + lang + ".ts");
    assert.match(labels, /inventory_query_product:/);
    assert.match(labels, /inventory_mutation_createProduct:/);
    assert.match(labels, /inventory_mutation_editProduct:/);
  }
  const mutation = tree.readText(`${server}/Gql/Product.Mutation.cs`);
  assert.ok(mutation.includes(".Authorize(global::Acme.Inventory.Core.InventoryPermission.Edit)"));
  const edit = tree.readText(`${root}/inventory/pages/edit.page.ts`);
  assert.match(edit, /EditPageLayoutComponent/);
  assert.ok(edit.includes("params.id ? this.labels.editTitle : this.labels.createTitle"));
  const markup = tree.readText(root + "/inventory/pages/edit.page.html");
  assert.match(edit, /this\.title\.set\(item\.name \|\| item\.id\)/);
  assert.ok(markup.includes('<edit-page-layout #editor [title]="entity ? labels.editTitle : labels.createTitle"'));
  assert.ok(markup.includes('[recordName]="entity ? title() : null"'));
  assert.ok(markup.includes('[form]="entityForm" [saveAction]="save" (saved)="onSaved()"'));
  assert.ok(markup.includes('(ngSubmit)="editor.submit()"'));
  assert.match(markup, /\(back\)="close\(\)"/);
  assert.doesNotMatch(markup, /fixedActions|<footer-toolbar/);
  assert.doesNotMatch(markup, /<nz-card|nzLayout="vertical"/);
  assert.ok(edit.includes("Validators.pattern(/\\S/)"));
  for (const file of tree.files.filter(file => file.endsWith(".ts"))) {
    const result = ts.transpileModule(tree.readText(file), { reportDiagnostics: true });
    assert.deepEqual(result.diagnostics, [], file);
  }
});

const conflict = {};
const angular = require("node:module").createRequire(path.resolve(__dirname, "../../geex-angular/package.json"));

test("generated routes enforce list, create and combined edit permissions with the shared Delon guard", async () => {
  const tree = await run(host());
  const source = tree.readText(root + "/inventory/inventory.routes.ts");
  angular("@angular/compiler");
  const { Injector, runInInjectionContext } = angular("@angular/core");
  const { ACLGuardService, ACLService, aclCanActivate } = angular("@delon/acl");
  const { Router } = angular("@angular/router");
  const { firstValueFrom } = angular("rxjs");
  const redirects = [];
  const injector = Injector.create({ providers: [
    ACLGuardService, ACLService, angular("@delon/util/config").AlainConfigService,
    { provide: Router, useValue: { navigateByUrl: url => redirects.push(url) } },
  ] });
  const bindings = { aclCanActivate, canLeaveGeexEdit() {}, AppPermission: new Proxy({}, { get: (_, key) => key }) };
  const exports = {};
  require("node:vm").runInNewContext(ts.transpile(source, { module: ts.ModuleKind.CommonJS }),
    { exports, require: () => bindings });
  const query = "inventory_query_product", create = "inventory_mutation_createProduct", edit = "inventory_mutation_editProduct";
  for (const [url, required] of [["", [query]], ["edit", [create]], ["edit/:id", [query, edit]]]) {
    const route = exports.inventoryRoutes.find(r => r.path === url);
    assert.equal(route.canActivate[0], aclCanActivate);
    assert.equal(route.data.pageIcon, undefined);
    assert.equal(route.data.prefixIcon, undefined);
    assert.equal(route.data.suffixIcon, undefined);
    if (url === "edit/:id") assert.equal(route.data.tab.reuse, "path");
    for (const granted of [[], [query], [create], [edit], [edit, query]]) {
      injector.get(ACLService).setRole(granted);
      const allowed = required.every(key => granted.includes(key));
      const result = runInInjectionContext(injector, () => aclCanActivate(route));
      assert.equal(await firstValueFrom(result), allowed, url + "/" + granted);
      assert.deepEqual(redirects.splice(0), allowed ? [] : ["/exception/403"]);
    }
  }
  injector.destroy();
});

test("standard generated editors leave action labels to the shared layout", async () => {
  const tree = await run(host());
  const markup = tree.readText(root + "/inventory/pages/edit.page.html");
  assert.doesNotMatch(markup, /\[(back|save)Text\]/);
  for (const locale of ["zh-CN", "en-US"]) {
    assert.doesNotMatch(tree.readText(root + "/inventory/i18n/" + locale + ".ts"), /^  (back|save):/m);
  }
});

test("new business modules inherit the host's exact framework package version for the analyzer", async () => {
  const input = host();
  const core = "server/Acme.Core/Acme.Core.csproj";
  const version = "[11.0.1-rc.1]";
  input.overwrite(core, input.readText(core).replace("11.0.0", version));
  const tree = await run(input);
  const project = tree.readText(server + "/Acme.Inventory.Core.csproj");
  for (const name of ["Geex.Common", "Geex.Analyzer"]) {
    assert.ok(project.includes(`Include="${name}" Version="${version}"`), project);
  }
});

test("a source-only host loads the matching analyzer as a compiler input", async () => {
  const input = host();
  const core = "server/Acme.Core/Acme.Core.csproj";
  input.overwrite(core, '<Project><ItemGroup><ProjectReference Include="../geex/framework_modules/Geex.Common/src/Geex.Common.csproj" /></ItemGroup></Project>');
  const project = (await run(input)).readText(server + "/Acme.Inventory.Core.csproj");
  assert.match(project, /<ProjectReference Include="\.\.\/\.\.\/\.\.\/geex\/framework_modules\/Geex\.Analyzer\/src\/Geex\.Analyzer\.csproj"[^>]*OutputItemType="Analyzer"[^>]*ReferenceOutputAssembly="false"/);
});

require("node:vm").runInNewContext(ts.transpileModule(
  fs.readFileSync(path.resolve(__dirname, "../../geex-angular/src/edit-conflict.ts"), "utf8"),
  { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } },
).outputText, { exports: conflict, require: angular });

const routed = {};
require("node:vm").runInNewContext(ts.transpileModule(
  fs.readFileSync(path.resolve(__dirname, "../../geex-angular/src/delon/base/routed-edit.component.base.ts"), "utf8"),
  { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022, experimentalDecorators: true } },
).outputText, {
  exports: routed,
  require: () => ({
    ...conflict, isEqual: angular("lodash-es").isEqual, signal: angular("@angular/core").signal,
    resetMutationDraft() {}, effect: run => run(() => {}),
    Component: () => type => type, inject() {}, viewChild: () => () => undefined, injectGeexCanLeave() {},
    RoutedComponent: class { can() { return true; } },
  }),
});

async function productEditor(tree) {
  const code = { ...name, name: "Code", edit: "omit" };
  tree ??= await run(host(), { ...spec, fields: [name, { ...amount, create: "required" }, code] });
  const source = tree.readText(root + "/inventory/pages/edit.page.ts");
  const editor = source.slice(source.indexOf("function editable"), source.indexOf("@Component"))
    + source.slice(source.indexOf("export class ProductEditPage"));
  const script = ts.transpileModule(editor, {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 },
  }).outputText;
  class FormControl {
    constructor(value, validators) { this.value = value; this.setValidators(validators); }
    setValidators(validators) { this.validator = validators?.length ? validators : null; }
    updateValueAndValidity() {}
  }
  const sandbox = {
    exports: {}, RoutedEditComponent: routed.RoutedEditComponent, AppPermission: new Proxy({}, { get: (_, key) => key }), FormControl, Validators: { required: "required", pattern: String },
    createProduct: "create", editProduct: "edit", productById: "byId",
    changedFields: (original, current) => Object.fromEntries(Object.entries(current).filter(([k, v]) => original[k] !== v)),
  };
  require("node:vm").runInNewContext(script, sandbox);
  const page = new sandbox.exports.ProductEditPage();
  const params = {}, saved = { id: "1", name: "First", amount: 10, code: "A", revision: "" };
  let title, bound = 0;
  Object.assign(page, {
    I18N: { Inventory: { createTitle: "New", fields: { name: "Name", amount: "Amount" } }, Geex: { http: { status: { 404: "Missing", 409: "Conflict" }, unknown: "Failed" } } },
    params: () => params, title: { set: name => title = name },
    fb: { build: controls => {
      const form = {
        controls, valid: true, updateValueAndValidity() {},
        get value() { return Object.fromEntries(Object.entries(controls).map(([key, c]) => [key, c.value])); },
        getRawValue() { return this.value; },
        getChanges(project = value => value) { return sandbox.changedFields(project(this.original), project(this.value)); },
      };
      form.original = form.value;
      return form;
    } },
    bindForm: form => {
      page.entityForm = form;
      if (!page.entity) for (const key of Object.keys(form.controls)) form.controls[key].value = saved[key];
      bound++;
    },
    msgSrv: { success() {} },
    apollo: { query: () => ({ firstValuePromise: async () => ({ data: { productById: { ...saved, revision: "r1" } } }) }) },
    mutation: { pending: () => false, run: async () => {
      return { createProduct: { ...saved }, editProduct: { ...saved, name: "Second" } };
    } },
  });
  return { page, params, saved, tree, title: () => title, bound: () => bound };
}

async function saveRecord(page) {
  const form = page.entityForm;
  const confirmed = await page.save(form);
  if (confirmed) form.original = form.value;
  return confirmed;
}

test("generated editor offers route retry for incomplete details and closes only on confirmed absence", async () => {
  const { page, params, saved, tree, bound } = await productEditor();
  const html = tree.readText(root + "/inventory/pages/edit.page.html");
  assert.match(html, /@if \(routeLoadFailed\(\)\) \{\s*<geex-edit-load-error \(retry\)="retryRouteLoad\(\)"/);
  assert.match(html, /@else if \(entityForm && !loading\(\)\)/);
  params.id = saved.id;
  let closed = 0;
  page.close = () => { closed++; };
  const reader = page.apollo;
  for (const response of [{ error: Error("offline") }, { data: {} }, { data: { productById: { id: "other" } } }]) {
    page.apollo = { query: () => ({ firstValuePromise: async () => response }) };
    await assert.rejects(page.onRouted(params));
  }
  assert.equal(bound(), 0);
  assert.equal(closed, 0);
  page.apollo = reader;
  await page.onRouted(params);
  assert.equal(bound(), 1);
  page.apollo = { query: () => ({ firstValuePromise: async () => ({ data: { productById: null } }) }) };
  await page.onRouted(params);
  assert.equal(closed, 1);
});

test("an empty generated edit skips version reads and writes until an editable field changes", async () => {
  const { page, params, saved } = await productEditor();
  await page.onRouted(params);
  assert.equal(await saveRecord(page), true);
  const events = [];
  page.I18N.Geex.editDraft = { noChanges: "Nothing changed" };
  page.msgSrv = { info: text => events.push(text), success: () => events.push("success") };
  page.apollo.query = () => {
    events.push("read");
    return { firstValuePromise: async () => ({ data: { productById: { ...saved, revision: "r1" } } }) };
  };
  page.mutation.run = async (_, { request }) => {
    events.push({ ...request });
    return { editProduct: { ...saved, ...request } };
  };
  page.entityForm.controls.code.value = "create-only";
  assert.equal(await saveRecord(page), false);
  assert.deepEqual(events, ["Nothing changed"]);
  page.entityForm.controls.amount.value = 0;
  assert.equal(await saveRecord(page), true);
  assert.deepEqual(events.slice(1), ["read", { id: "1", revision: "r1", amount: 0 }, "success"]);
  assert.equal(await saveRecord(page), false);
  assert.deepEqual(events.slice(4), ["Nothing changed"]);
});

test("only full record access can edit after a confirmed create if navigation was blocked", async () => {
  for (const extra of [[], ["inventory_query_product"], ["inventory_mutation_editProduct"], ["inventory_mutation_editProduct", "inventory_query_product"]]) {
    const { page, params, tree, saved } = await productEditor();
    const writes = [], reads = [];
    const canEdit = extra.length === 2;
    page.can = permission => permission === "inventory_mutation_createProduct" || extra.includes(permission);
    await page.onRouted(params);
    const html = tree.readText(root + "/inventory/pages/edit.page.html");
    assert.ok(html.includes('[form]="entityForm" [saveAction]="save" (saved)="onSaved()"'));
    assert.ok(html.includes('(ngSubmit)="editor.submit()"'));
    const pending = Promise.withResolvers();
    page.mutation.run = (...args) => {
      assert.equal(args.length, 3);
      const [op, input] = args;
      writes.push([op, input]);
      return op === "create" ? pending.promise : { editProduct: saved };
    };
    page.apollo.query = () => {
      reads.push("read");
      return { firstValuePromise: async () => ({ data: { productById: { ...saved, revision: "r1" } } }) };
    };
    const saving = saveRecord(page);
    assert.equal(page.entity, undefined);
    pending.resolve({ createProduct: saved });
    assert.equal(await saving, true);
    assert.equal(page.entity.id, "1");
    const destinations = [];
    page.router = {
      currentNavigation: () => null,
      createUrlTree: ([step]) => { assert.equal(step, "../"); return "/inventory"; },
      serializeUrl: path => path,
    };
    page.tabs = { closeCurrent: ({ fallbackUrl }) => { destinations.push(fallbackUrl); return false; } };
    await page.onSaved();
    assert.deepEqual(destinations, [extra.includes("inventory_query_product") ? "/inventory" : "/"], extra.join(", "));
    page.entityForm.controls.name.value = "Second";
    await saveRecord(page);
    assert.deepEqual(reads, canEdit ? ["read"] : []);
    assert.deepEqual(writes.map(([op]) => op), canEdit ? ["create", "edit"] : ["create"]);
  }
});

test("a routed edit rechecks the active record and edit rights after reading a committed revision", async () => {
  const { page, params, saved } = await productEditor();
  await page.onRouted(params);
  await saveRecord(page);
  const pending = Promise.withResolvers();
  page.apollo.query = () => ({ firstValuePromise: () => pending.promise });
  let writes = 0;
  page.mutation.run = async () => { writes++; return { editProduct: saved }; };
  page.entityForm.controls.name.value = "Edit in progress";
  const saving = saveRecord(page);
  page.can = () => false;
  pending.resolve({ data: { productById: { ...saved, revision: "r1" } } });
  assert.equal(await saving, false);
  assert.equal(writes, 0);
});

test("a successful save refreshes the record title and edit rules before any later submission", async () => {
  const { page, params, tree, title, bound } = await productEditor();
  await page.onRouted(params);
  assert.ok(page.entityForm.controls.amount.validator);
  await saveRecord(page);
  assert.equal(title(), "First");
  assert.equal(page.entityForm.controls.amount.validator, null);
  assert.equal(page.entityForm.controls.code.validator, null);
  assert.equal(page.entityForm.controls.name.value, "First");
  page.entityForm.controls.name.value = "Second";
  assert.equal(bound(), 1);
  await saveRecord(page);
  assert.equal(title(), "Second");
  assert.equal(bound(), 1);
  assert.match(tree.readText(root + "/inventory/pages/edit.page.html"), /@if \(!entity\).*<nz-form-item>.*code/);
});

test("generated list rows carry the revision used to review a selection", async () => {
  const { tree } = await productEditor();
  const operations = tree.readText(root + "/inventory/graphql/operations.gql");
  const { definitions } = require("graphql").parse(operations);
  const brief = definitions.find(def => def.name.value === "ProductBrief");
  assert.ok(brief.selectionSet.selections.some(field => field.name.value === "revision"));
});

test("ordinary generated reviews distinguish legacy, missing and malformed records", async () => {
  const { page, params, saved } = await productEditor();
  page.msgSrv.error = () => assert.fail("ordinary review cannot require a post-save revision");
  let stored = { ...saved, revision: "" };
  page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { productById: stored } }) });
  params.id = saved.id;
  await page.onRouted(params);
  const form = page.entityForm;
  await page.checkDataChange();
  assert.equal(page.editConflict.has(form), false);
  assert.equal(page.entityForm, form);
  stored = { id: saved.id };
  await assert.rejects(page.checkDataChange(), /Unexpected record detail/);
  const errors = [];
  page.msgSrv.error = text => errors.push(text);
  stored = null;
  await page.checkDataChange();
  assert.deepEqual(errors, ["Missing"]);
  assert.equal(page.editConflict.has(form), true);
  form.controls.name.value = "Local draft";
  page.mutation.run = () => assert.fail("missing records cannot be overwritten");
  assert.equal(await saveRecord(page), false);
  assert.equal(form.controls.name.value, "Local draft");
});

test("a first edit accepts an explicitly empty legacy revision and requires the committed version next", async () => {
  const { page, params, saved, tree } = await productEditor();
  const writes = [], errors = [];
  let stored = { ...saved, revision: "" };
  page.msgSrv.error = text => errors.push(text);
  page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { productById: { ...stored } } }) });
  page.mutation.run = async (_, { request }) => {
    writes.push({ ...request });
    stored = { ...stored, ...request };
    return { editProduct: { ...stored } };
  };
  params.id = saved.id;
  await page.onRouted(params);
  page.entityForm.controls.name.value = "Second";
  assert.equal(await saveRecord(page), true);
  assert.deepEqual(writes, [{ id: saved.id, name: "Second", revision: "" }]);
  page.entityForm.controls.name.value = "Third";
  assert.equal(await saveRecord(page), false);
  assert.deepEqual(errors, ["Failed"]);
  assert.equal(writes.length, 1);
  stored.revision = "r1";
  assert.equal(await saveRecord(page), true);
  assert.deepEqual(writes[1], { id: saved.id, name: "Third", revision: "r1" });
  const entity = tree.readText(server + "/Entities/Product.cs");
  assert.ok(entity.includes('public string Revision { get; set => field = value ?? ""; } = "";'));
  assert.match(entity, /this\.RequireRevision\(request\.Id, request\.Revision\);/);
  assert.doesNotMatch(entity, /private void CheckRevision/);
});

test("a retained editor reads the committed revision only before its next edit", async () => {
  const { page, params, saved } = await productEditor();
  const writes = [], reads = [];
  let stored;
  page.apollo.query = options => {
    reads.push([options.query, options.variables.id, options.fetchPolicy]);
    return { firstValuePromise: async () => ({ data: { productById: stored } }) };
  };
  page.mutation.run = async (op, { request }) => {
    writes.push([op, { ...request }]);
    const result = { ...saved, ...stored, ...request };
    stored = { ...result, revision: "r" + writes.length };
    return { createProduct: result, editProduct: result };
  };
  await page.onRouted(params);
  await saveRecord(page);
  assert.equal(page.entity.id, saved.id);
  assert.deepEqual(reads, []);
  page.entityForm.controls.name.value = "Second";
  page.entityForm.controls.amount.value = null;
  await saveRecord(page);
  assert.deepEqual(writes[1], ["edit", { id: "1", revision: "r1", name: "Second", amount: null }]);
  page.entityForm.controls.amount.value = 0;
  await saveRecord(page);
  assert.deepEqual(writes[2], ["edit", { id: "1", revision: "r2", amount: 0 }]);
  assert.deepEqual(reads, [["byId", "1", "no-cache"], ["byId", "1", "no-cache"]]);

  params.id = "1";
  await page.onRouted(params);
  stored = { ...stored, revision: "concurrent" };
  page.entityForm.controls.name.value = "Third";
  await saveRecord(page);
  assert.equal(writes[3][1].revision, "r3", "the first edit uses the routed detail's original version");
  assert.equal(reads.length, 3);
});

test("a retained editor reviews the first changed detail once and reads again only on retry", async () => {
  const { page, params, saved } = await productEditor();
  await page.onRouted(params);
  await saveRecord(page);
  const form = page.entityForm;
  form.controls.name.value = "Draft";
  let reads = 0, writes = 0;
  const reviewed = [];
  page.apollo.query = () => ({ firstValuePromise: async () => {
    reads++;
    return { data: { productById: { ...saved, name: "Remote " + reads, revision: "r" + reads } } };
  } });
  page.mutation.run = async () => { writes++; };
  page.mutation.reviewChanges = async rows => {
    reviewed.push(rows.find(row => row.label === "Name").latest);
    return reviewed.length === 1 ? "keep" : "refresh";
  };
  assert.equal(await saveRecord(page), false);
  assert.equal(reads, 1);
  assert.deepEqual(reviewed, ["Remote 1"]);
  assert.equal(form.controls.name.value, "Draft");
  assert.equal(await saveRecord(page), false);
  assert.equal(reads, 2);
  assert.deepEqual(reviewed, ["Remote 1", "Remote 2"]);
  assert.equal(page.entity.revision, "r2");
  assert.equal(writes, 0);
});

test("a failed or conflicting read keeps the created record and form values for retry", async () => {
  const { page, params, saved } = await productEditor();
  await page.onRouted(params);
  await saveRecord(page);
  const form = page.entityForm, writes = [], messages = [];
  form.controls.name.value = "Next edit";
  page.msgSrv.error = text => messages.push(text);
  page.mutation.run = async (op, { request }) => { writes.push([op, request.revision]); };
  page.mutation.reviewChanges = async () => { messages.push("Conflict"); return "keep"; };
  const current = { ...saved, revision: "r1" };
  for (const item of [new Error("forbidden"), null, saved, { ...current, code: "B" }, { ...current, amount: 0 }]) {
    page.apollo.query = () => ({ firstValuePromise: async () => {
      if (item instanceof Error) throw item;
      return { data: { productById: item } };
    } });
    await saveRecord(page);
    assert.deepEqual(writes, []);
    assert.equal(page.entity.id, "1");
    assert.equal(page.entityForm, form);
    assert.equal(form.controls.name.value, "Next edit");
  }
  assert.deepEqual(messages, ["Missing", "Failed", "Conflict", "Conflict"]);
  page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { productById: current } }) });
  await saveRecord(page);
  assert.deepEqual(writes, []);
  assert.equal(page.editConflict.has(form), true);
  page.mutation.reviewChanges = async () => "refresh";
  page.apollo.query = () => ({ firstValuePromise: async () => { throw Error("offline"); } });
  await saveRecord(page);
  assert.equal(page.entityForm, form);
  assert.equal(form.controls.name.value, "Next edit");
  page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { productById: { ...current, name: "Remote", revision: "r2" } } }) });
  await saveRecord(page);
  assert.equal(page.entityForm.controls.name.value, "Remote");
  assert.equal(page.entity.revision, "r2");
  assert.deepEqual(writes, []);
});

test("review labels follow appended editable fields without exposing dictionary methods", async () => {
  const file = root + "/inventory/pages/edit.page.ts";
  const initial = { ...spec, fields: [name, { ...name, name: "Code", edit: "omit" }] };
  const generateInitial = () => run(host("name: String! code: String!"), initial);
  const extended = { ...initial, fields: [...initial.fields, { ...name, name: "Get", type: "bool" }] };
  const labels = async (tree, get) => {
    const { page } = await productEditor(tree);
    page.I18N.Inventory.fields = { name: "Name", code: "Code", get };
    return { ...page.editReview.labels() };
  };
  const tree = await generateInitial();
  const original = tree.readText(file);
  assert.deepEqual(await labels(tree, () => "fallback"), { name: "Name" });
  const appended = await run(tree, extended);
  const next = appended.readText(file);
  assert.deepEqual(await labels(appended, "Get"), { name: "Name", get: "Get" });
  assert.equal(next, (await run(host(), extended)).readText(file));
  const prior = await generateInitial();
  prior.overwrite(file, original.replace("    project: editable,\n", "")
    .replace(/    labels: \(\) => \(\{[\s\S]*?\n    \}\),/, "    labels: () => this.labels.fields,"));
  const older = await generateInitial();
  older.overwrite(file, prior.readText(file)
    .replace("read: (id: string) => this.readRecord(id)", "read: (id: string) => this.readCommitted(id)")
    .replace('(record !== null && (record.id !== id || typeof record.revision !== "string"))', "(record && record.id !== id)"));
  assert.equal((await run(older, extended)).readText(file), next);
  assert.equal((await run(prior, extended)).readText(file), next);
  const custom = await generateInitial();
  custom.overwrite(file, original.replace("name: this.labels.fields.name,", "name: this.customTitle,"));
  await assert.rejects(run(custom, extended), /Local changes.*<geex:reviewLabels>/);
  const missing = await generateInitial();
  missing.overwrite(file, original.replace(/^ *\/\/ <\/?geex:reviewLabels>\n/gm, ""));
  await assert.rejects(run(missing, extended), /Local changes.*<geex:reviewLabels>/);
});

test("conflict review uses the same trimmed editable fields as the generated edit request", async () => {
  const { page, params, saved } = await productEditor();
  params.id = saved.id;
  await page.onRouted(params);
  const form = page.entityForm;
  form.controls.name.value = "  Local  ";
  form.controls.code.value = "create-only";
  const writes = [];
  let review;
  page.mutation.run = async (_, { request }) => { writes.push({ ...request }); };
  page.mutation.conflicted = true;
  page.apollo.query = () => ({ firstValuePromise: async () => ({
    data: { productById: { ...saved, name: "Remote", revision: "r2" } },
  }) });
  page.mutation.reviewChanges = async (rows, allow) => {
    review = { rows: Array.from(rows, row => ({ ...row })), allow };
    return "keep";
  };
  assert.equal(await saveRecord(page), false);
  assert.deepEqual(writes, [{ id: "1", revision: "r1", name: "Local" }]);
  assert.deepEqual(review, {
    rows: [{ label: "Name", baseline: "First", latest: "Remote", draft: "Local", changed: true }],
    allow: true,
  });
  assert.equal(page.entityForm, form);
  assert.equal(form.controls.name.value, "  Local  ");
});

test("missing target on first edit keeps the generated draft and retries only the detail query", async () => {
  const { page, params, saved } = await productEditor();
  params.id = saved.id;
  await page.onRouted(params);
  const form = page.entityForm;
  form.controls.name.value = "Draft";
  const calls = [];
  page.close = () => assert.fail("lost the editor");
  page.msgSrv.error = () => {};
  page.mutation.run = async op => { calls.push(op); page.mutation.notFound = true; };
  page.apollo.query = options => ({ firstValuePromise: async () => {
    calls.push(options.query);
    return { data: { productById: null } };
  } });
  for (let i = 0; i < 2; i++) assert.equal(await saveRecord(page), false);
  assert.deepEqual(calls, ["edit", "byId", "byId"]);
  assert.equal(page.entityForm, form);
  assert.equal(form.controls.name.value, "Draft");
  assert.equal(page.editConflict.has(form), true);
});

test("a missing dependency does not invalidate the original edit when the target is unchanged", async () => {
  const { page, params, saved } = await productEditor();
  params.id = saved.id;
  await page.onRouted(params);
  const form = page.entityForm;
  form.controls.name.value = "Draft";
  page.mutation.run = async () => { page.mutation.notFound = true; };
  page.mutation.reviewChanges = async () => assert.fail("original target did not change");
  assert.equal(await saveRecord(page), false);
  assert.equal(page.editConflict.has(form), false);
  assert.equal(form.controls.name.value, "Draft");
});

test("a rejected edit retries only the read until a complete refresh, then uses the reviewed version once", async () => {
  const { page, params, saved, tree } = await productEditor();
  params.id = "1";
  await page.onRouted(params);
  assert.match(tree.readText(root + "/inventory/pages/edit.page.html"), /\[conflict\]="editConflict"/);
  const form = page.entityForm, writes = [];
  form.controls.name.value = "Local";
  page.msgSrv.error = () => {};
  page.mutation.conflicted = true;
  page.mutation.reviewChanges = async () => "keep";
  page.mutation.run = async (op, { request }) => { writes.push([op, request.revision]); };
  await saveRecord(page);
  await saveRecord(page);
  page.mutation.reviewChanges = async () => "refresh";
  for (const item of [new Error("offline"), null, saved, { ...saved, id: "2", revision: "r2" }]) {
    page.apollo.query = () => ({ firstValuePromise: async () => {
      if (item instanceof Error) throw item;
      return { data: { productById: item } };
    } });
    assert.equal(await saveRecord(page), false);
    assert.equal(page.entityForm, form);
    assert.equal(form.controls.name.value, "Local");
    assert.equal(page.entity.revision, "r1");
    assert.deepEqual(writes, [["edit", "r1"]]);
  }
  page.apollo.query = () => ({ firstValuePromise: async () => ({ data: { productById: { ...saved, name: "Remote", revision: "r2" } } }) });
  await page.editConflict.retry(form);
  assert.equal(page.entityForm.controls.name.value, "Remote");
  assert.equal(page.entity.revision, "r2");
  assert.deepEqual(writes, [["edit", "r1"]]);
  page.entityForm.controls.name.value = "Reviewed";
  await saveRecord(page);
  assert.deepEqual(writes, [["edit", "r1"], ["edit", "r2"]]);
});

test("keeps text search distinct from zero and false in direct links and older filter sections", async () => {
  const active = { ...name, name: "Active", type: "bool" };
  const file = root + "/inventory/pages/list.page.ts";
  const complete = { ...spec, fields: [name, amount, active] };
  const current = (await run(host(), complete)).readText(file);
  assert.match(current, /name: \{ position: "queryParams", default: null, type: "string" \}/);
  for (const key of ["amount", "active"]) {
    assert.ok(current.includes(`${key}: { position: "queryParams", default: null }`));
    assert.ok(current.includes(`${key}: params.${key} ?? undefined,`));
  }
  const tree = await run(host(), { ...spec, fields: [name, amount] });
  tree.overwrite(file, tree.readText(file)
    .replace(', type: "string"', ''));
  assert.equal((await run(tree, complete)).readText(file), current);
});

test("lets the layout size generated fields while retaining alignment, localized flags and the strict list query", async () => {
  const quantity = { ...amount, name: "Quantity", type: "int" };
  const active = { ...name, name: "Active", type: "bool" };
  const tree = await run(host(), { ...spec, fields: [name, amount, quantity, active] });
  const list = tree.readText(root + "/inventory/pages/list.page.ts");
  assert.doesNotMatch(list, /\bwidth\s*:/);
  assert.match(list, /fixed: "left", index: "name" }/);
  assert.match(list, /index: "amount", className: "text-right" }/);
  assert.match(list, /index: "quantity", className: "text-right" }/);
  assert.match(list, /index: "active", type: "yn", className: "text-center"/);
  assert.match(list, /query: listQuery,[^\n]*errorPolicy: "none"/);
});

test("keeps nullable flags blank instead of displaying a negative value", async () => {
  const active = { ...amount, name: "Active", type: "bool" };
  const list = (await run(host(), { ...spec, fields: [name, active] })).readText(root + "/inventory/pages/list.page.ts");
  assert.match(list, /format: row => row\.active == null \? "" : row\.active \? this\.labels\.yes : this\.labels\.no/);
});

const listFile = root + "/inventory/pages/list.page.ts";
const listSpec = {
  ...spec,
  fields: [name, amount, { ...amount, name: "Quantity", type: "int" }, { ...amount, name: "Active", type: "bool" }],
};
const extendedList = { ...spec, fields: [...listSpec.fields, { ...name, name: "Sku" }] };
const sizedColumns = `    { title: this.labels.fields.name, width: 180, fixed: "left", index: "name" },
    { title: this.labels.fields.amount, width: 144, index: "amount", className: "text-right" },
    { title: this.labels.fields.quantity, width: 120, index: "quantity", className: "text-right" },
    { title: this.labels.fields.active, width: 104, index: "active", type: "yn", className: "text-center", format: row => row.active == null ? "" : row.active ? this.labels.yes : this.labels.no },`;
const plainFlags = sizedColumns.replace(', type: "yn"', "").replace(/, format: .* },$/, " },");

async function hostWithColumns(columns) {
  const tree = await run(host(), listSpec);
  const source = tree.readText(listFile).replace(/<geex:columns>\n[\s\S]*?\n    \/\/ <\/geex:columns>/,
    `<geex:columns>\n${columns}\n    // </geex:columns>\n    { title: "Extra", width: 230 },`);
  assert.ok(source.includes(columns));
  tree.overwrite(listFile, source);
  return tree;
}

for (const [version, columns] of [
  ["fixed widths and localized flags", sizedColumns],
  ["fixed widths and plain flags", plainFlags],
  ["plain flags without widths or pinning", plainFlags.replace(/, width: \d+(?:, fixed: "left")?/g, "")],
]) {
  test("appending list fields upgrades original columns with " + version, async () => {
    const tree = await hostWithColumns(columns);
    const updated = (await run(tree, extendedList)).readText(listFile);
    const managed = updated.split("// </geex:columns>")[0];
    assert.doesNotMatch(managed, /\bwidth\s*:/);
    assert.match(managed, /fixed: "left", index: "name"/);
    assert.match(managed, /index: "active", type: "yn".*format: row => row\.active == null \? ""/);
    assert.match(managed, /fields\.sku, index: "sku"/);
    assert.match(updated, /\{ title: "Extra", width: 230 }/);
  });
}

for (const [change, columns] of [
  ["custom width", sizedColumns.replace("width: 180", "width: 230")],
  ["integer width on a decimal", sizedColumns.replace("width: 144", "width: 120")],
  ["custom format", sizedColumns.replace(/format: .* },$/, "format: row => String(row.active) },")],
]) {
  test("appending list fields reports a conflict without overwriting " + change, async () => {
    const tree = await hostWithColumns(columns);
    const original = tree.readText(listFile);
    const manifest = tree.readText(".geex/business/inventory.json");
    await assert.rejects(run(tree, extendedList), /Local changes.*<geex:columns>/);
    assert.equal(tree.readText(listFile), original);
    assert.equal(tree.readText(".geex/business/inventory.json"), manifest);
  });
}

test("appends to untouched field guards and preserves custom validation", async () => {
  const file = `${server}/Entities/Product.cs`;
  const extended = { ...spec, fields: [name, { ...name, name: "Sku" }] };
  const tree = await run(host());
  const legacy = tree.readText(file).replaceAll("global::Geex.BusinessException(global::Geex.GeexExceptionType.", "BusinessException(GeexExceptionType.");
  tree.overwrite(file, legacy);
  const updated = (await run(tree, extended)).readText(file);
  assert.equal(updated, (await run(host(), extended)).readText(file));

  const custom = await run(host());
  custom.overwrite(file, legacy.replace("Name is required.", "Custom rule."));
  await assert.rejects(run(custom, extended), /Local changes.*<geex:create>/);
  assert.match(custom.readText(file), /Custom rule/);
});

test("appending fields upgrades an untouched legacy review and list without changing custom fields", async () => {
  const tree = await run(host());
  tree.overwrite("inventory.graphql", inventorySchema() + "\nextend type Product { customValue: String }");
  const gql = root + "/inventory/graphql/operations.gql";
  const editor = root + "/inventory/pages/edit.page.ts";
  tree.overwrite(gql, tree.readText(gql).replace("  id\n  revision", "  id")
    .replace("  ...ProductBrief\n", "  ...ProductBrief\n  revision\n  customValue\n"));
  tree.overwrite(editor, tree.readText(editor)
    .replace("read: (id: string) => this.readRecord(id)", "read: (id: string) => this.readCommitted(id)")
    .replace('(record !== null && (record.id !== id || typeof record.revision !== "string"))', "(record && record.id !== id)"));
  const result = await run(tree, { ...spec, fields: [name, amount] });
  assert.match(result.readText(gql), /fragment ProductBrief on Product \{\n  id\n  revision\n/);
  assert.match(result.readText(gql), /\.\.\.ProductBrief\n  customValue/);
  assert.ok(result.readText(editor).includes("read: (id: string) => this.readRecord(id)"));
  assert.match(result.readText(editor), /typeof record\.revision !== "string"/);
});

test("appending fields leaves custom lookups and renamed editor methods intact", async () => {
  const file = root + "/inventory/pages/edit.page.ts";
  const custom = `
function checkRelated(record: { id: string } | undefined, id: string) {
  if (record === undefined || (record && record.id !== id)) throw new Error("Missing relation");
}
`;
  for (const renamed of [false, true]) {
    const tree = await run(host());
    let source = tree.readText(file);
    if (renamed) source = source.replace("read: (id: string) => this.readRecord(id)", "read: (id: string) => this.readCommitted(id)")
      .replaceAll("readRecord(", "loadRecord(");
    tree.overwrite(file, source + custom);
    const result = (await run(tree, { ...spec, fields: [name, amount] })).readText(file);
    assert.ok(result.endsWith(custom));
    assert.match(result, /amount: this\.labels\.fields\.amount/);
    if (renamed) {
      assert.doesNotMatch(result, /this\.readRecord\(/);
      assert.match(result, /read: \(id: string\) => this\.readCommitted\(id\)/);
    }
  }
});

test("appending fields never moves a custom selection from another operation", async () => {
  const file = root + "/inventory/graphql/operations.gql";
  const tree = await run(host());
  const custom = "\nfragment Custom on Product {\n  ...ProductBrief\n  revision\n}\n";
  tree.overwrite(file, tree.readText(file).replace("  id\n  revision", "  id") + custom);
  const next = await run(tree, { ...spec, fields: [name, amount] });
  assert.ok(next.readText(file).endsWith(custom));
});

test("appending fields preserves business code and synchronizes query, display, clear and create-only inputs", async () => {
  const tree = await run(host());
  const entity = `${server}/Entities/Product.cs`;
  const query = `${server}/Gql/Product.Query.cs`;
  tree.overwrite(query, tree.readText(query).replaceAll(/ *\[global::HotChocolate\.GraphQLName\("[^"]+"\)\]\n/g, ""));
  tree.overwrite(entity, tree.readText(entity).replace("uow.Attach(this);", "CheckStock();\n        uow.Attach(this);"));
  const extended = { ...spec, fields: [name, amount, { ...name, name: "Sku", edit: "omit" }] };
  const result = await run(tree, extended);
  const read = file => result.readText(`${root}/inventory/${file}`);
  assert.match(result.readText(entity), /CheckStock\(\);/);
  assert.match(result.readText(entity), /if \(request.Amount.HasValue\) Amount = request.Amount.Value;/);
  assert.match(result.readText(query), /request.Amount.HasValue/);
  assert.doesNotMatch(result.readText(query), /GraphQLName/);
  const edit = result.readText(`${server}/Abstractions/Requests/EditProduct.Request.cs`);
  assert.match(edit, /Optional<decimal\?> Amount/);
  assert.doesNotMatch(edit, /Sku/);
  assert.match(read("graphql/operations.gql"), /\n  amount\n/);
  assert.match(read("pages/list.page.ts"), /index: "amount"/);
  assert.match(read("pages/edit.page.ts"), /amount: value.amount \?\? null/);
  assert.match(read("i18n/zh-CN.ts"), /金额/);
  result.overwrite("inventory.graphql", inventorySchema("name: String! sku: String!"));
  const again = await run(result, extended);
  for (const file of result.files) assert.equal(again.readText(file), result.readText(file), file);
});

test("binds the permission class even when its name is also a mutation method", async t => {
  for (const member of ["Create", "Edit"]) {
    const module = member + "Order";
    const tree = await run(host(), { ...spec, module, entity: "OrderPermission" });
    const core = "Acme." + module;
    const folder = "server/modules/" + core + "/" + core + ".Core/Gql/OrderPermission";
    const permission = "global::" + core + ".Core." + module + "Permission";
    const mutation = tree.readText(folder + ".Mutation.cs");
    for (const verb of ["Create", "Edit"])
      assert.ok(mutation.includes("." + verb + "OrderPermission(default!)).Authorize(" + permission + "." + verb + ")"));
    assert.equal(tree.readText(folder + ".Query.cs").split(".Authorize(" + permission + ".Query)").length, 3);

    const { dir, inspect, refusesWrite } = await openBusinessClient(t, tree);
    const valid = inspect();
    assert.equal(valid.ok, true, valid.message);
    const shadowed = mutation.replace(permission + "." + member, module + "Permission." + member);
    fs.writeFileSync(path.join(dir, folder + ".Mutation.cs"), shadowed);
    refusesWrite(new RegExp("Check " + module + "Permission authorization"));
  }
});

test("keeps entity inputs plain and binds only GraphQL references to the entity in the consuming namespace", async () => {
  for (const entity of ["Inventory", "Type", "Task"]) {
    const tree = await run(host(), { ...spec, entity });
    for (const kind of ["Create", "Edit", "Query"]) {
      const request = tree.readText(server + "/Abstractions/Requests/" + kind + entity + ".Request.cs");
      assert.doesNotMatch(request, /IRequest|MediatX|\.Entities\./);
      assert.ok(request.includes("public sealed partial record " + kind + entity + "Request"));
    }
    for (const file of ["Gql/" + entity + ".Query.cs", "Gql/" + entity + ".Mutation.cs"]) {
      const source = tree.readText(server + "/" + file);
      const binding = "using " + entity + " = global::Acme.Inventory.Core.Entities." + entity + ";";
      assert.ok(source.includes("namespace Acme.Inventory.Core.Gql;\n\n" + binding), file);
      if (file.endsWith(".Mutation.cs")) assert.match(source, /using Acme\.Inventory\.Core\.Entities;/);
    }
  }
});

test("appending string titles matches a fresh editor and upgrades only the original unmarked title", async () => {
  const file = root + "/inventory/pages/edit.page.ts";
  const title = { ...name, name: "Title", create: "optional", edit: "clearable" };
  const initial = { ...spec, fields: [amount] };
  const withTitle = { ...spec, fields: [amount, title] };
  const both = { ...spec, fields: [amount, title, name] };
  const fresh = await run(host(), both);
  const expected = fresh.readText(file);
  assert.match(expected, /this\.title\.set\(item\.name \|\| item\.title \|\| item\.id\)/);
  const older = code => code.replace("    if (item && form) this.rememberSaved(item);\n    else this.entity = item;", "    this.entity = item;");
  for (const mode of ["generated", "unmarked", "legacy", "custom"]) {
    let tree = await run(host("name: String"), initial);
    if (mode !== "generated") {
      const source = tree.readText(file).replace(/^ *\/\/ <\/?geex:recordName>\n/gm, "");
      tree.overwrite(file, mode === "legacy" ? older(source) : mode === "custom" ? source.replace("this.title.set(item.id)", "this.title.set(display(item))") : source);
    }
    tree = await run(tree, withTitle);
    if (mode !== "custom") assert.match(tree.readText(file), /this\.title\.set\(item\.title \|\| item\.id\)/);
    tree = await run(tree, both);
    tree.overwrite("inventory.graphql", inventorySchema());
    if (mode === "custom") assert.match(tree.readText(file), /this\.title\.set\(display\(item\)\)/);
    else assert.equal(tree.readText(file), mode === "legacy" ? older(expected) : expected);
    assert.equal((await run(tree, both)).readText(file), tree.readText(file));
  }
});

test("updates only unmodified creation controls when extending an editor", async () => {
  const file = root + "/inventory/pages/edit.page.html";
  const code = { ...name, name: "Code", edit: "omit" };
  const next = { ...spec, fields: [name, code, amount] };
  const expected = (await run(host(), next)).readText(file);
  for (const custom of [false, true]) {
    const tree = await run(host("name: String! code: String!"), { ...spec, fields: [name, code] });
    const old = tree.readText(file);
    tree.overwrite(file, custom ? old.replace("<nz-form-item>", "<nz-form-item class=\"local\">") : old);
    if (custom) await assert.rejects(run(tree, next), /Local changes/);
    else assert.equal((await run(tree, next)).readText(file), expected);
  }
});

test("refuses to partially apply fields over a customized generated record name", async () => {
  const file = root + "/inventory/pages/edit.page.ts";
  const tree = await run(host("name: String"), { ...spec, fields: [amount] });
  tree.overwrite(file, tree.readText(file).replace("this.title.set(item.id)", "this.title.set(display(item))"));
  const snapshot = () => tree.files.filter(f => f !== "/contract.json").map(f => [f, tree.readText(f)]);
  const original = snapshot();
  await assert.rejects(run(tree, { ...spec, fields: [amount, name] }), /edit\.page\.ts.*recordName/);
  assert.deepEqual(snapshot(), original);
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

test("rejects host operation and fragment collisions before registering the module", async () => {
  for (const [file, text, key] of [
    [root + "/identity/graphql/user.operations.gql", "query productById { viewer { id } }", "operation productById"],
    [root + "/identity/graphql/edit.gql", "mutation editProduct { updateViewer { id } }", "operation editProduct"],
    ["client/admin/ClientApp/src/app/shared/graphql/fragments.graphql", "fragment ProductBrief on User { id }", "fragment ProductBrief"],
  ]) {
    const tree = host();
    tree.create(file, text);
    const registry = tree.readText(root + "/module-registry.ts");
    await assert.rejects(run(tree), e => e.message.includes("GraphQL " + key) && e.message.includes(file));
    assert.equal(tree.readText(root + "/module-registry.ts"), registry);
    assert.equal(tree.exists(".geex/business/inventory.json"), false);
    assert.equal(tree.exists(root + "/inventory/graphql/operations.gql"), false);
    assert.equal(tree.exists(server + "/Gql/Product.Mutation.cs"), false);
  }
});

test("keeps operation and fragment namespaces separate when checking a host", async () => {
  const tree = host();
  tree.create(root + "/identity/other.gql", "fragment product on User { id } query ProductBrief { viewer { ...product } }");
  tree.create(root + "/identity/blank.gql", "# fragment ProductBrief on User { id }");
  const initial = await run(tree);
  const next = await run(initial, { ...spec, fields: [name, amount] });
  assert.match(next.readText(root + "/inventory/graphql/operations.gql"), /amount/);
});

test("keeps GraphQL names unique across modules and the input separate from the manifest", async () => {
  const tree = await run(host());
  const registry = root + "/module-registry.ts";
  const before = tree.readText(registry);
  for (const entity of ["Product", "ProductById", "CreateProduct", "EditProduct"]) {
    await assert.rejects(run(tree, { ...spec, module: "Catalog", entity }), /GraphQL operation .*Catalog.*Inventory/);
    assert.equal(tree.readText(registry), before);
    assert.equal(tree.exists(".geex/business/catalog.json"), false);
    assert.equal(tree.exists(root + "/catalog/index.ts"), false);
  }
  for (const contract of [".geex/business/inventory.json", "./.geex/business/inventory.json"]) {
    await assert.rejects(runner.runSchematic("generate", { contract }, tree), /separate input contract/);
  }
  const catalog = await run(tree, { ...spec, module: "Catalog", entity: "CatalogItem" });
  const extended = await run(catalog, { ...spec, fields: [name, amount] });
  assert.match(extended.readText(registry), /catalog\.menuContribution/);
  assert.match(extended.readText(server + "/Entities/Product.cs"), /Amount/);
});

test("rejects C# record collisions before initial generation or an incremental change", async () => {
  for (const field of ["Clone", "EqualityContract", "Equals", "GetHashCode", "PrintMembers", "ToString",
    "CreateProductRequest", "EditProductRequest", "QueryProductRequest"]) {
    const input = { ...spec, fields: [name, { ...amount, name: field }] };
    for (const tree of [host(), await run(host())]) {
      const files = () => {
        const content = {};
        tree.visit(file => { if (file !== "/contract.json") content[file] = tree.readText(file); });
        return content;
      };
      const before = files();
      await assert.rejects(run(tree, input), new RegExp(field + ".*request record"));
      assert.deepEqual(files(), before);
    }
  }
});

test("only rejects a type name on fields that belong to that request", async () => {
  const tree = await run(host(), { ...spec, fields: [
    name, { ...amount, name: "EditProductRequest", edit: "omit" },
    { ...amount, name: "QueryProductRequest", filter: false }, { ...amount, name: "GetType" },
  ] });
  const request = kind => tree.readText(`${server}/Abstractions/Requests/${kind}Product.Request.cs`);
  assert.match(request("Create"), /EditProductRequest \{ get;/);
  assert.match(request("Edit"), /QueryProductRequest \{ get;/);
  assert.doesNotMatch(request("Query"), / QueryProductRequest \{ get;/);
});

test("rejects generated name collisions before writing and allows contextual TypeScript names", async () => {
  for (const [input, conflict] of [
    [{ module: "Default" }, /Default.*default/],
    [{ module: "Locale" }, /conflicting binding locale/],
    [{ entity: "Class" }, /Class.*class/],
    [{ entity: "Edit" }, /Edit.*member/],
    [{ fields: [{ ...name, name: "Pi" }] }, /Pi.*pagination/],
    [{ fields: [{ ...name, name: "Ps" }] }, /Ps.*pagination/],
    [{ fields: [{ ...amount, name: "Sort" }] }, /Sort.*sort/],
    ...["Checked", "Disabled", "Expand", "ShowExpand", "ClassName"].map(key => [
      { fields: [{ ...name, name: key, filter: false }, amount] }, new RegExp(key + ".*STData"),
    ]),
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
  const result = await run(host(), {
    ...spec, entity: "Type",
    fields: [
      name, { ...amount, name: "Pi", filter: false }, { ...amount, name: "Sort", filter: false },
      { ...name, name: "Checked", list: false }, { ...name, name: "Disabled", list: false },
    ],
  });
  assert.match(result.readText(`${root}/inventory/pages/list.page.ts`), /index: "sort"/);
  assert.match(result.readText(`${root}/inventory/pages/edit.page.ts`), /disabled: new FormControl/);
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
    assert.match(template, /\[form\]=/, file);
    assert.match(template, /\[saveAction\]="save"/, file);
    assert.match(template, /\(saved\)=/, file);
    assert.doesNotMatch(template, /fixedActions|<footer-toolbar/, file);
    if (file.startsWith("settings/")) {
      const actions = template.match(/<ng-container editActions>([\s\S]*?)<\/ng-container>/)?.[1] ?? "";
      assert.match(actions, /<button\b[^>]*\(click\)="resetValue\(\)"/, file);
    }
  }
});

async function openGeneratedBusiness(t, tree) {
  const { checkModules } = await import("../bin/modules.mjs");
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
    checkModules({ root: dir, admin, manifest: {} }, (id, ok, message, level) => {
      if (id.startsWith("business.")) checks.push({ ok, message, level });
    });
    assert.equal(checks.length, 1);
    return checks[0];
  };
  return { dir, admin, inspect, checkModules };
}

test("business checks accept an explicitly typed permission constructor and reject a mismatched key", async t => {
  const { dir, inspect } = await openGeneratedBusiness(t, await run(host()));
  const file = path.join(dir, server, "Inventory.Permission.cs");
  const explicit = fs.readFileSync(file, "utf8").replaceAll('= new("', '= new InventoryPermission("');
  fs.writeFileSync(file, explicit);
  assert.equal(inspect().ok, true);
  assert.equal(inspect().level, undefined);
  fs.writeFileSync(file, explicit.replace("mutation_createProduct", "mutation_editProduct"));
  assert.match(inspect().message, /Permission.Create/);
  fs.writeFileSync(file, explicit.replace("query_product", "query_ product"));
  assert.match(inspect().message, /Permission.Query/);
});

test("business checks flag custom permission values for review and reject missing declarations", async t => {
  const { dir, inspect } = await openGeneratedBusiness(t, await run(host()));
  const file = path.join(dir, server, "Inventory.Permission.cs");
  const original = fs.readFileSync(file, "utf8");
  fs.writeFileSync(file, original.replace('new("query_product");',
    'new InventoryPermission(QueryKey);\n    private const string QueryKey = "query_product";'));
  const review = inspect();
  assert.equal(review.ok, true);
  assert.equal(review.level, "warning");
  assert.match(review.message, /InventoryPermission.Query.*inventory_query_product/);
  fs.writeFileSync(file, original.replace("Permission Query ", "Permission QueryOther "));
  assert.equal(inspect().ok, false);
});

test("existing routes can rename their local guard without changing the required permissions", async t => {
  const { dir, inspect } = await openGeneratedBusiness(t, await run(host()));
  const file = path.join(dir, root, "inventory/inventory.routes.ts");
  const routes = `
    const requireAccess = (key: AppPermission) => () => inject(ACLService).can(key) || inject(Router).parseUrl("/exception/403");
    export const inventoryRoutes = [
      { path: "", component: ProductListPage, canActivate: [requireAccess(AppPermission.inventory_query_product)] },
      { path: "edit", component: ProductEditPage, canDeactivate: [canLeaveGeexEdit], canActivate: [requireAccess(AppPermission.inventory_mutation_createProduct)] },
      { path: "edit/:id", component: ProductEditPage, canDeactivate: [canLeaveGeexEdit], data: {tab: {reuse: "path"}},
        canActivate: [requireAccess(AppPermission.inventory_query_product), requireAccess(AppPermission.inventory_mutation_editProduct)] },
    ];`;
  for (const helper of ["requireAccess", "requirePermission"]) {
    const local = routes.replaceAll("requireAccess", helper);
    fs.writeFileSync(file, local);
    assert.equal(inspect().ok, true, helper);
    fs.writeFileSync(file, local.replace("inventory_mutation_editProduct", "inventory_query_product"));
    assert.match(inspect().message, /Check route/);
  }
  const standardList = routes.replace("canActivate: [requireAccess(AppPermission.inventory_query_product)]",
    'canActivate: [aclCanActivate], data: { guard: AppPermission.inventory_query_product, guard_url: "/exception/403" }');
  fs.writeFileSync(file, standardList);
  assert.equal(inspect().ok, true);
  fs.writeFileSync(file, standardList.replace("guard: AppPermission.inventory_query_product", "guard: AppPermission.inventory_mutation_editProduct"));
  assert.match(inspect().message, /Check route/);
});

test("business checks accept equivalent single-role guards and review combined project guards", async t => {
  const { dir, inspect } = await openGeneratedBusiness(t, await run(host()));
  const file = path.join(dir, root, "inventory/inventory.routes.ts");
  const source = fs.readFileSync(file, "utf8");
  const query = "AppPermission.inventory_query_product";
  for (const value of ["{ role: [" + query + "] }", '{ role: [' + query + '], mode: "oneOf" }', "[" + query + "]"]) {
    fs.writeFileSync(file, source.replace("guard: " + query, "guard: " + value));
    const result = inspect();
    assert.equal(result.ok, true, result.message);
    assert.equal(result.level, undefined, value);
  }
  fs.writeFileSync(file, source.replace("guard: " + query, "guard: { role: projectRoles() }"));
  assert.equal(inspect().level, "warning");
  for (const value of [query, '"inventory_query_product"', "true", "{}"]) {
    fs.writeFileSync(file, source.replace("guard: " + query, "guard: { role: " + value + " }"));
    assert.match(inspect().message, /Check route/, value);
  }
  const split = source.replace('guard: { mode: "allOf", role: [' + query + ', AppPermission.inventory_mutation_editProduct] }',
    "guard: " + query);
  fs.writeFileSync(file, split);
  assert.equal(inspect().ok, false);
  for (const options of ["mode: editMode", 'mode: "allOf", except: invert']) {
    const editGuard = roles => 'const editMode = "allOf" as const, invert = false;\n' + source.replace(
      'mode: "allOf", role: [' + query + ', AppPermission.inventory_mutation_editProduct]',
      options + ", role: [" + roles.join(", ") + "]");
    for (const roles of [[query], [query, "AppPermission.inventory_mutation_createProduct"]]) {
      fs.writeFileSync(file, editGuard(roles));
      assert.match(inspect().message, /Check route inventory\/edit\/:id/);
    }
    fs.writeFileSync(file, editGuard([query, "AppPermission.inventory_mutation_editProduct"]));
    assert.equal(inspect().level, "warning");
  }
  const combined = 'import { projectGuard } from "./access";\n' +
    split.replaceAll("[aclCanActivate]", "[aclCanActivate, projectGuard]");
  fs.writeFileSync(file, combined);
  const review = inspect();
  assert.equal(review.level, "warning", review.message);
  assert.match(review.message, /edit\/:id.*inventory_mutation_editProduct/);
  fs.writeFileSync(file, combined.replace(query, "AppPermission.inventory_mutation_createProduct"));
  assert.equal(inspect().ok, false);
});

test("business checks bind authorization to its field independently of arguments and descriptions", async t => {
  const { dir, inspect } = await openGeneratedBusiness(t, await run(host()));
  const file = path.join(dir, server, "Gql/Product.Query.cs");
  const source = fs.readFileSync(file, "utf8");
  const permission = "global::Acme.Inventory.Core.InventoryPermission.Query";
  for (const argument of ["default(QueryProductRequest)!", "null!"]) {
    fs.writeFileSync(file, source.replace("Product(default!)", "Product(" + argument + ")"));
    const result = inspect();
    assert.equal(result.ok, true, result.message);
    assert.equal(result.level, undefined);
  }
  const described = source.replace(".Authorize(", '.Description("Product list; https://example.org/docs").Authorize(');
  fs.writeFileSync(file, described);
  assert.equal(inspect().ok, true);
  for (const policy of ["ResolvePolicy()", "Policies.Query"]) {
    fs.writeFileSync(file, described.replace(permission, policy));
    const review = inspect();
    assert.equal(review.level, "warning", review.message);
    assert.match(review.message, /Product.*inventory_query_product/);
  }
  for (const invalid of ["", ".Authorize()", ".Authorize(null!)", ".Authorize(InventoryPermission.Edit)",
    '.Authorize("inventory_mutation_editProduct")', '.Description(".Authorize(InventoryPermission.Query)")']) {
    fs.writeFileSync(file, described.replace(".Authorize(" + permission + ")", invalid));
    assert.match(inspect().message, /Check Product authorization/, invalid);
  }
});

async function openBusinessClient(t, tree) {
  const client = "client/admin/ClientApp";
  tree.create("server/Acme.Server/Acme.Server.csproj", "<Project />");
  tree.create(client + "/package.json", '{"dependencies":{"@geexcode/geex-angular":"11.0.0"}}');
  tree.create(client + "/node_modules/@geexcode/geex-angular/package.json", '{"version":"11.0.0"}');
  tree.create(client + "/node_modules/@graphql-codegen/cli/index.js", `
    exports.loadCodegenConfig = () => ({config: {schema: ["local.gql"]}});
    exports.CodegenContext = class {};
    exports.generate = () => [{filename: "client.gql.ts", content: "current"}];
  `);
  const business = await openGeneratedBusiness(t, tree);
  const output = path.join(business.admin, "client.gql.ts");
  const check = (...args) => require("node:child_process").spawnSync(process.execPath,
    [path.resolve(__dirname, "../bin/geex.mjs"), "check", ...args], { cwd: business.admin, encoding: "utf8" });
  function refusesWrite(reason) {
    fs.writeFileSync(output, "previous");
    const result = check("--write", "--json");
    assert.equal(result.status, 1, result.stdout);
    assert.match(result.stdout, reason);
    assert.equal(fs.readFileSync(output, "utf8"), "previous");
  }
  return { ...business, output, check, refusesWrite };
}

test("geex check --write allows an extra Delon restriction when the project guard requires query access", async t => {
  const { dir, output, check, refusesWrite } = await openBusinessClient(t, await run(host()));
  const file = path.join(dir, root, "inventory/inventory.routes.ts");
  const query = "AppPermission.inventory_query_product";
  const edit = "AppPermission.inventory_mutation_editProduct";
  const routes = fs.readFileSync(file, "utf8").replace("export const inventoryRoutes", `
    import { inject } from "@angular/core";
    import { ACLService } from "@delon/acl";
    const requireAccess = (key: AppPermission) => () => inject(ACLService).can(key);
    export const inventoryRoutes`)
    .replace("[aclCanActivate]", "[requireAccess(" + query + "), aclCanActivate]")
    .replace("guard: " + query, "guard: " + edit);
  fs.writeFileSync(file, routes.replace("requireAccess(" + query, "requireAccess(" + edit));
  refusesWrite(/Check route inventory\//);
  const withGuard = guard => routes.replace("guard: " + edit, "guard: " + guard);
  fs.writeFileSync(file, withGuard("{ ability: " + edit + " }"));
  refusesWrite(/Check route inventory\//);
  for (const guard of [edit, "{ ability: [" + edit + "] }"]) {
    fs.writeFileSync(file, withGuard(guard));
    fs.writeFileSync(output, "previous");
    const result = check("--write", "--json");
    assert.equal(result.status, 0, result.stdout);
    const business = JSON.parse(result.stdout).checks.find(c => c.id === "business.inventory");
    assert.equal(business.level, "warning");
    assert.match(business.message, /inventory\/ requires inventory_query_product/);
    assert.equal(fs.readFileSync(output, "utf8"), "current");
  }
});

test("geex check --write requires both edit permissions before refreshing a client", async t => {
  const { dir, output, check, refusesWrite } = await openBusinessClient(t, await run(host()));
  const file = path.join(dir, root, "inventory/inventory.routes.ts");
  const original = fs.readFileSync(file, "utf8");
  const custom = original.replace("export const inventoryRoutes", `
    import { inject } from "@angular/core";
    import { ACLService } from "@delon/acl";
    function projectGuard() { return inject(ACLService).can(AppPermission.inventory_query_product); }
    export const inventoryRoutes`).replace("[aclCanActivate]", "[projectGuard]");
  fs.writeFileSync(file, custom.replace('mode: "allOf"', 'mode: "oneOf"'));
  refusesWrite(/Check route inventory\/edit\/:id/);
  fs.writeFileSync(file, original.replace("guard: AppPermission.inventory_query_product", "guard: { role: AppPermission.inventory_query_product }"));
  refusesWrite(/Check route inventory\//);
  fs.writeFileSync(file, custom);
  const query = path.join(dir, server, "Gql/Product.Query.cs");
  const described = fs.readFileSync(query, "utf8").replace("Product(default!))",
    'Product(default(QueryProductRequest)!)).Description("Product list")');
  fs.writeFileSync(query, described.replace(".Authorize(global::Acme.Inventory.Core.InventoryPermission.Query)", ""));
  refusesWrite(/Check Product authorization/);
  fs.writeFileSync(query, described.replace("InventoryPermission.Query", "InventoryPermission.Edit"));
  refusesWrite(/Check Product authorization/);
  fs.writeFileSync(query, described);
  const accepted = check("--write", "--json");
  assert.equal(accepted.status, 0, accepted.stdout);
  const business = JSON.parse(accepted.stdout).checks.find(c => c.id === "business.inventory");
  assert.equal(business.level, "warning");
  assert.match(business.message, /inventory\/.*inventory_query_product/);
  assert.equal(fs.readFileSync(output, "utf8"), "current");
  const readOnly = check();
  assert.equal(readOnly.status, 0, readOnly.stdout);
  assert.match(readOnly.stdout, /\[WARN\] business.inventory.*inventory_query_product/);
  fs.writeFileSync(file, original.replace("guard: AppPermission.inventory_query_product", "guard: { role: [AppPermission.inventory_query_product] }"));
  fs.writeFileSync(output, "previous");
  const standard = check("--write");
  assert.equal(standard.status, 0, standard.stdout);
  assert.doesNotMatch(standard.stdout, /\[WARN\] business.inventory/);
  assert.equal(fs.readFileSync(output, "utf8"), "current");
});

test("checks actual generated business bindings even when both permission names still occur", async t => {
  const { dir, admin, inspect, checkModules } = await openGeneratedBusiness(t, await run(host()));
  assert.equal(inspect().ok, true, inspect().message);
  const routesFile = path.join(admin, "src/app/app.routes.ts");
  fs.writeFileSync(routesFile, 'export const routes = [{ path: "inventory", redirectTo: "identity" }];');
  assert.match(inspect().message, /route.*\/inventory/i);
  fs.writeFileSync(routesFile, 'export const routes = [];');
  const localeDir = path.join(admin, "src/app/modules/core/i18n/en-US");
  fs.mkdirSync(localeDir, { recursive: true });
  fs.writeFileSync(path.join(localeDir, "index.ts"), "export default { Inventory: {} };");
  assert.match(inspect().message, /i18n.*Inventory/);
  fs.writeFileSync(path.join(localeDir, "index.ts"), "export default { Common: {} };");
  assert.equal(inspect().ok, true, inspect().message);
  const duplicate = path.join(dir, ".geex/business/catalog.json");
  fs.writeFileSync(duplicate, JSON.stringify({ ...spec, module: "Catalog" }));
  const diagnostics = [];
  checkModules({ root: dir, admin, manifest: {} }, (id, ok, message) => {
    if (!ok && id.startsWith("business.")) diagnostics.push(message);
  });
  assert.ok(diagnostics.some(message => /GraphQL operation product conflicts/.test(message)));
  fs.unlinkSync(duplicate);
  const module = root + "/inventory/";
  const key = "inventory_mutation_createProduct";
  for (const [file, old, wrong, expected] of [
    [root + "/module-registry.ts", 'from "./inventory"', 'from "./other"', /registry/],
    [root + "/module-registry.ts", "m.inventoryRoutes", "m.otherRoutes", /loadChildren/],
    [module + "inventory.routes.ts", key, "inventory_mutation_editProduct", /route/],
    [module + "inventory.routes.ts", 'mode: "allOf"', 'mode: "oneOf"', /route/],
    [module + "inventory.routes.ts", 'mode: "allOf", ', '', /route/],
    [module + "inventory.routes.ts", "guard: AppPermission.inventory_query_product", "guard: { role: [AppPermission.inventory_mutation_editProduct] }", /route/],
    [module + "inventory.routes.ts", "guard: AppPermission.inventory_query_product", "guard: [AppPermission.inventory_query_product, AppPermission.inventory_mutation_editProduct]", /route/],
    [module + "inventory.routes.ts", 'mode: "allOf"', 'mode: "allOf", except: true', /route/],
    [module + "inventory.routes.ts", 'mode: "allOf"', 'mode: "allOf", ability: [1]', /route/],
    [module + "inventory.routes.ts", "canActivate: [aclCanActivate]", "canActivate: []", /route/],
    [module + "inventory.routes.ts", "guard: AppPermission.inventory_query_product", "unused: AppPermission.inventory_query_product", /route/],
    [module + "inventory.routes.ts", "canDeactivate: [canLeaveGeexEdit]", "canDeactivate: []", /guard/],
    [module + "inventory.routes.ts", 'reuse: "path"', 'reuse: "full"', /reuse/],
    [module + "index.ts", 'link: "/inventory"', 'link: "/other"', /menu/],
    [module + "i18n/en-US.ts", key, key + "_obsolete", /en-US/],
    [module + "graphql/operations.gql", "skip: $skip, take: $take", "skip: $take, take: $skip", /skip/],
    [module + "graphql/operations.gql", "createProduct(request:", "editProduct(request:", /createProduct/],
    [server + "/Inventory.Permission.cs", "mutation_createProduct", "mutation_editProduct", /Permission.Create/],
    [server + "/Gql/Product.Mutation.cs", "InventoryPermission.Edit", "InventoryPermission.Create", /EditProduct/],
    [server + "/Gql/Product.Query.cs", "global::Acme.Inventory.Core.InventoryPermission", "global::Other.Inventory.Core.InventoryPermission", /Product/],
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

test("Page and optional nullable values use typed query and edit bindings", async () => {
  const tree = await run(host(), {
    ...spec, entity: "Page", fields: [name, { ...name, name: "Comment", create: "optional", filter: false }],
  });
  const pages = root + "/inventory/pages/";
  const list = tree.readText(pages + "list.page.ts");
  assert.match(list, /page as listQuery/);
  assert.match(list, /query: listQuery/);
  assert.match(list, /this.tabs.open\(/);
  const edit = tree.readText(pages + "edit.page.ts");
  assert.match(edit, /save = async \(form: GeexTypedFormGroup<FormValue>\)/);
  assert.match(edit, /form\.getChanges\(editable\)/);
  assert.match(edit, /item\?\.comment != null \? \[Validators.required/);
  assert.match(tree.readText(pages + "edit.page.html"), /nzRequired\]="entity\?\.comment != null"/);
});
