import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { test } from "node:test";
import devkit from "@angular-devkit/core";
import { buildSchema, extendSchema, Kind, parse, validate } from "graphql";
import ts from "typescript";

const libs = path.resolve(import.meta.dirname, "../..");
const templates = path.resolve(import.meta.dirname, "../files/extensions");
const read = file => fs.readFileSync(file, "utf8").replaceAll("\r\n", "\n");
const files = root => fs.readdirSync(root, { recursive: true, withFileTypes: true })
  .filter(entry => entry.isFile())
  .map(entry => path.relative(root, path.join(entry.parentPath, entry.name)).replaceAll("\\", "/")).sort();

function walk(file, visit) {
  const source = ts.createSourceFile(file, read(file), ts.ScriptTarget.Latest, true);
  function traverse(node) {
    visit(node);
    ts.forEachChild(node, traverse);
  }
  traverse(source);
}

function operations(root) {
  const documents = [];
  for (const relative of files(root).filter(file => file.endsWith(".ts"))) {
    const file = path.join(root, relative);
    const fragments = new Map();
    walk(file, node => {
      if (!ts.isTaggedTemplateExpression(node) || node.tag.getText() !== "gql") return;
      const type = node.parent.type;
      assert.ok(type && ts.isTypeReferenceNode(type) && type.typeArguments?.length === 2, file);
      const template = node.template;
      let source = ts.isTemplateExpression(template) ? template.head.text : template.text;
      if (ts.isTemplateExpression(template)) {
        for (const { expression, literal } of template.templateSpans) {
          // 仅解析同一文件中已声明的静态片段, 保证校验的文档与发送的操作一致.
          assert.ok(ts.isIdentifier(expression) && fragments.has(expression.text), file);
          source += fragments.get(expression.text) + literal.text;
        }
      }
      const document = parse(source);
      if (document.definitions.every(def => def.kind === Kind.FRAGMENT_DEFINITION)) {
        assert.ok(ts.isVariableDeclaration(node.parent) && ts.isIdentifier(node.parent.name), file);
        assert.ok(node.parent.parent.flags & ts.NodeFlags.Const, file);
        fragments.set(node.parent.name.text, source);
        return;
      }
      const names = document.definitions.filter(def => def.kind === Kind.OPERATION_DEFINITION).map(def => def.name?.value);
      assert.equal(names.length, 1, file);
      assert.ok(names[0], file);
      documents.push({ name: names[0], document, file });
    });
  }
  return documents;
}

function passwords(root, expected) {
  for (const [relative, count] of Object.entries(expected)) {
    const file = path.join(root, relative);
    let actual = 0;
    walk(file, node => {
      if (ts.isCallExpression(node) && node.expression.getText() === "passwordDigest") actual++;
    });
    assert.equal(actual, count, file);
  }
}

test("login, registration, link, create, reset and password change use the same conversion", () => {
  passwords(templates, {
    "authentication/pages/login.page.ts": 1, "authentication/pages/register.page.ts": 1,
    "authentication/pages/user-login-link.page.ts": 2, "identity/pages/user/edit.page.ts": 2,
    "authentication/pages/forgot-password.page.ts": 1,
    "identity/pages/me/my-profile.page.ts": 3,
    "multi-tenant/components/tenant-edit/tenant-edit.component.ts": 1,
  });
});

async function checkDeactivationDate(file) {
  let field, map;
  walk(file, node => {
    if (ts.isFunctionDeclaration(node) && node.name?.text === "editableUserFields") map = node.getText();
    if (ts.isPropertyAssignment(node) && node.name.getText() === "deactivationDate" &&
        ts.isObjectLiteralExpression(node.initializer)) {
      field = node.initializer.properties.filter(p => !["title", "description"].includes(p.name.getText()))
        .map(p => p.getText()).join(",");
    }
  });
  assert.ok(field && map, file);
  const js = ts.transpile(`export const date = { ${field} }; export ${map}`,
    { module: ts.ModuleKind.ESNext, target: ts.ScriptTarget.ES2022 });
  const { date: { ui, ...schema }, editableUserFields } = await import("data:text/javascript," + encodeURIComponent(js));
  assert.equal(ui.widget, "date");
  assert.equal(ui.format, "yyyy-MM-dd");
  const validate = await new devkit.json.schema.CoreSchemaRegistry().compile({
    type: "object", properties: { deactivationDate: schema },
  });
  for (const [date, expected] of [["2026-12-16", "2026-12-16"], ["", null]]) {
    const form = { isEnable: true, deactivationDate: date };
    assert.equal((await validate(form)).success, true, file);
    assert.equal(editableUserFields(form).deactivationDate, expected);
  }
  assert.equal((await validate({ deactivationDate: "2026-02-30" })).success, false);
}

test("user editor validates a cleared date and sends an explicit cancellation", () =>
  checkDeactivationDate(path.join(templates, "identity/pages/user/edit.page.ts")));

test("approval inbox and template filters include all chosen organizations", async () => {
  const dir = path.join(templates, "approval-flows/pages");
  const source = read(path.join(dir, "list-filter.ts"));
  const js = ts.transpile(source, { module: ts.ModuleKind.ESNext, target: ts.ScriptTarget.ES2022 });
  const { approvalListFilter } = await import("data:text/javascript," + encodeURIComponent(js));
  assert.equal(approvalListFilter({ filterText: "", filterOrgCodes: [] }), undefined);
  assert.deepEqual(approvalListFilter({ filterText: "test", filterOrgCodes: ["AA", "BB"] }), {
    name: { contains: "test" }, orgCode: { in: ["AA", "BB"] },
  });
  for (const page of ["inbox", "list"]) {
    const text = read(path.join(dir, page, "list.page.ts"));
    assert.match(text, /filter: approvalListFilter\(params\)/);
    assert.doesNotMatch(text, /request:\s*\{[^}]*\borgCode\b/);
  }
});

test("flow categories bind their loaded list and save through the guarded draft", () => {
  const calls = new Set();
  walk(path.join(templates, "approval-flows/pages/tags/tags.page.ts"), node => {
    if (ts.isCallExpression(node)) calls.add(node.expression.getText());
  });
  for (const call of ["this.draft.bind", "this.draft.save"]) assert.ok(calls.has(call), call);
  const routes = read(path.join(templates, "approval-flows/pages/approval-flows-pages.routes.ts"));
  assert.match(routes, /component:\s*ApprovalTagsPage,\s*canDeactivate:\s*\[canLeaveGeexEdit\]/);
});

test("authentication routes expose registration and sign in without placeholder screens", () => {
  const routes = read(path.join(templates, "authentication/pages/authentication.routes.ts"));
  assert.match(routes, /path: "register", component: UserRegisterComponent/);
  assert.match(routes, /path: "login", component: UserLoginComponent/);
  assert.doesNotMatch(routes, /path: "(?:lock|register-result)"/);
});

test("settings use the schema edit permission only for write actions", () => {
  const root = path.join(templates, "settings");
  assert.doesNotMatch(read(path.join(root, "settings.menu.ts")), /\bacl:/);
  assert.match(read(path.join(root, "pages/setting-list.page.ts")), /acl: AppPermission\.settings_mutation_editSetting/);
  const routes = read(path.join(root, "pages/settings-pages.routes.ts"));
  assert.match(routes, /guard: AppPermission\.settings_mutation_editSetting/);
  assert.match(routes, /canActivate: \[aclCanActivate\]/);
  assert.deepEqual([...routes.matchAll(/path: "([^"]+)", \.\.\.editSettingRoute/g)].map(match => match[1]), ["edit/:name"]);
  assert.ok(routes.includes('{ path: "edit", redirectTo: "", pathMatch: "full" }'));
});

test("installed modules never depend on an operation left over from an earlier sync", () => {
  const paths = files(templates);
  for (const file of paths.filter(file => file.endsWith(".gql") || file.endsWith(".gql.ts"))) {
    const pair = file.endsWith(".ts") ? file.slice(0, -3) : file + ".ts";
    assert.ok(paths.includes(pair), file);
  }
});

const packages = fs.readdirSync(libs).filter(name => name.startsWith("geex-extensions-"));
const documents = packages.flatMap(pkg => operations(path.join(libs, pkg, "src")).map(doc => ({ ...doc, pkg })));

test("headless packages declare named, typed operations without duplicate owners", () => {
  const owners = new Map();
  for (const { name, pkg } of documents) {
    assert.ok(!owners.has(name), [name, pkg, owners.get(name)].join(" "));
    owners.set(name, pkg);
  }
  for (const name of ["createBlobObject", "createPayment", "checkTenant", "currentUser", "activeSettings", "generateCaptcha"]) {
    assert.ok(owners.has(name), name);
  }
});

for (const host of ["TEMPLATE", "PLATFORM"]) {
  const root = process.env["GEEX_" + host + "_ROOT"];
  const schemaFile = process.env["GEEX_" + host + "_SCHEMA"];
  if (!root && !schemaFile) continue;
  assert.ok(root && schemaFile, "Set both root and schema for " + host);
  const admin = path.join(root, "client/admin/ClientApp");
  const app = path.join(admin, "src/app");
  test(host + " validates actual headless documents against its own executable schema", t => {
    const { dependencies } = JSON.parse(read(path.join(admin, "package.json")));
    const schema = buildSchema(read(schemaFile));
    // Local extensions must compose with the server contract regardless of loader order.
    extendSchema(schema, parse(read(path.join(app, "shared/graphql/schema.gql"))));
    const installed = documents.filter(({ pkg }) => dependencies["@geexcode/" + pkg]);
    assert.ok(installed.length);
    const errors = installed.flatMap(({ name, document }) =>
      validate(schema, document).map(e => name + " " + e.message));
    t.diagnostic(installed.length + " operations from " + new Set(installed.map(op => op.pkg)).size + " packages");
    assert.deepEqual(errors, []);
  });
  if (host === "TEMPLATE") {
    test("installed official extension modules match the shipped source and generated files", t => {
      const modules = JSON.parse(read(path.join(admin, ".geex/modules.json"))).modules;
      assert.ok(Object.keys(modules).length);
      for (const [name, entry] of Object.entries(modules)) {
        const template = path.join(templates, entry.template ?? name);
        const actual = path.join(admin, entry.path);
        const source = files(template);
        assert.deepEqual(files(actual), source, name);
        for (const relative of source) {
          assert.equal(read(path.join(actual, relative)), read(path.join(template, relative)), name + "/" + relative);
        }
        t.diagnostic(name + " " + source.length);
      }
    });
  } else {
    test("Platform supports clearing the scheduled user deactivation", () =>
      checkDeactivationDate(path.join(app, "features/identity/user/pages/user-edit.page.ts")));
    test("Platform identity keeps all account entry points on the shared conversion", () => {
      passwords(path.join(app, "features"), {
        "auth/pages/login.page.ts": 1, "auth/pages/register.page.ts": 1,
        "auth/pages/forgot-password.page.ts": 1,
        "tenant/components/tenant-edit/tenant-edit.component.ts": 1,
        "identity/user/pages/user-edit.page.ts": 2, "personal/pages/my-profile.page.ts": 2,
      });
    });
  }
}
