import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import { createRequire } from "node:module";
import path from "path";
import { fileURLToPath } from "node:url";
import ts from "typescript";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const srcRoot = path.resolve(__dirname, "..");

describe("delon core boundary", () => {
  it("compiles the shipped compact admin theme from either package entry", async () => {
    const root = path.join(srcRoot, "..");
    const dist = path.join(root, "dist");
    const entry = "./styles/admin.less";
    const manifest = dir => JSON.parse(fs.readFileSync(path.join(dir, "package.json"), "utf8"));
    // Some Angular Less resolvers probe a physical include path without consulting package exports.
    assert.ok(manifest(root).files.includes("styles"));
    assert.equal(fileURLToPath(import.meta.resolve("@geexcode/geex-angular/styles/admin.less")), path.join(root, entry));
    assert.equal(manifest(dist).exports[entry].default, entry);
    for (const file of fs.readdirSync(path.join(root, "styles"))) {
      assert.deepEqual(fs.readFileSync(path.join(dist, "styles", file)), fs.readFileSync(path.join(root, "styles", file)));
    }
    const less = createRequire(import.meta.resolve("ng-packagr"))("less");
    const { css } = await less.render(`
      @import 'ng-zorro-antd/code-editor/style/entry.less';
      @import './admin.less';
      .geex-white-wordmark(url('./brand.png'), 33%);
    `, {
      filename: path.join(dist, "styles", "consumer.less"), paths: [path.join(root, "node_modules")], rewriteUrls: "all",
    });
    assert.match(css, /--geex-primary:\s*#6050d8/);
    assert.match(css, /\bbody\s*\{[^}]*font-size:\s*12px/);
    assert.match(css, /--geex-sticky-top:\s*calc\(40px \+ 35px\)/);
    assert.match(css, /--geex-panel-gap:\s*10px/);
    assert.match(css, /--geex-panel-gap:\s*12px/);
    // Less can turn scroll-state(...) into an invalid "scroll-state (...)" in a combined query.
    assert.match(css, /@container not \(scroll-state\(stuck: left\) or scroll-state\(stuck: right\)\)/);
    assert.match(css, /\.st \.text-truncate\.ant-table-cell-fix-left-last::after\s*\{[^}]*translateX\(100%\)/);
    assert.match(css, /\.st \.text-truncate\.ant-table-cell-fix-right-first::after\s*\{[^}]*translateX\(-100%\)/);
    assert.match(css, /mask:\s*url\([^)]*brand\.png/);
  });

  it("exports Delon base surface from public-api", () => {
    const api = fs.readFileSync(path.join(srcRoot, "public-api.ts"), "utf8");
    assert.match(api, /from "\.\/delon"/);
  });

  it("declares Delon peers in package.json", () => {
    const pkg = JSON.parse(fs.readFileSync(path.join(srcRoot, "..", "package.json"), "utf8"));
    assert.ok(pkg.peerDependencies["@delon/abc"]);
    assert.ok(pkg.peerDependencies["@delon/theme"]);
    assert.ok(pkg.peerDependencies["ng-zorro-antd"]);
  });

  it("provides GeexReuseTabStrategy and GeexRouter sources", () => {
    assert.equal(fs.existsSync(path.join(__dirname, "router/geex-router.ts")), true);
    assert.equal(fs.existsSync(path.join(__dirname, "router/geex-reuse-tab.strategy.ts")), true);
    assert.equal(fs.existsSync(path.join(__dirname, "base/routed.component.base.ts")), true);
    assert.equal(fs.existsSync(path.join(__dirname, "layout/list-page-layout.component.ts")), true);
  });

  it("exports Modal and TreeTable bases from delon index", () => {
    const index = fs.readFileSync(path.join(__dirname, "index.ts"), "utf8");
    assert.match(index, /modal\.component\.base/);
    assert.match(index, /tree-table\.component\.base/);
  });
});

describe("delon override hooks", () => {
  it("documents only supported override hooks in the Delon surface", () => {
    const readme = fs.readFileSync(path.join(srcRoot, "../README.md"), "utf8");
    const surface = readme.split("## Delon surface")[1].split("### Extension contracts")[0];
    assert.doesNotMatch(surface, /filterBatchIds/);
    const file = path.join(srcRoot, "../dist/index.d.ts");
    const declarations = ts.createSourceFile(file, fs.readFileSync(file, "utf8"), ts.ScriptTarget.Latest);
    const classes = declarations.statements.filter(ts.isClassDeclaration);
    const hooks = [...surface.matchAll(/^\| `(\w+)` \| `(\w+)\(/gm)];
    assert.ok(hooks.length, "missing protected methods table");
    for (const [, owner, hook] of hooks) {
      const base = classes.find(node => node.name?.text === owner);
      assert.ok(base?.members.some(member => ts.isMethodDeclaration(member) && member.name.text === hook &&
        member.modifiers?.some(modifier => modifier.kind === ts.SyntaxKind.ProtectedKeyword)), owner + "." + hook);
    }
  });

  it("type-checks the shipped edit and batch examples against the public entry point", () => {
    const readme = fs.readFileSync(path.join(srcRoot, "../dist/README.md"), "utf8").replaceAll("\r\n", "\n");
    assert.equal(readme, fs.readFileSync(path.join(srcRoot, "../README.md"), "utf8").replaceAll("\r\n", "\n"));
    const examples = [...readme.matchAll(/```ts\n([\s\S]*?)\n```/g)].map(match => match[1]);
    const save = examples.find(code => code.includes("form.getChanges(editable)"));
    const batch = examples.find(code => code.includes("this.reviewedOperation(rows"));
    assert.ok(save && batch);
    const [fields, action] = save.split("// Inside a RoutedEditComponent");
    assert.ok(action);
    const consumer = `
      import { GeexEditConflict, RoutedEditComponent, RoutedListComponent, type GeexTypedFormGroup } from "@geexcode/geex-angular";
      import type { TypedDocumentNode } from "apollo-angular";
      type RoleBrief = { id: string; name: string; isStatic: boolean; revision: string };
      type RoleRow = RoleBrief & { defaultRoleRevision: string };
      declare const role: RoleBrief;
      const recovery = new GeexEditConflict();
      const actions = { current: () => true, read: async () => role, apply: (value: RoleBrief) => {} };
      recovery.reject(role, { ...actions, confirm: async () => true });
      recovery.reject(role, { ...actions, review: async value => value.isStatic ? "keep" : "refresh" });
      // @ts-expect-error A refresh still needs an operator decision.
      recovery.reject(role, actions);
      declare const deleteRole: TypedDocumentNode<{ deleteRole?: boolean | null }, { targets: Array<{ id: string; revision: string }> }>;
      declare module "@geexcode/geex-angular" {
        interface GeexI18n { Identity: { role: { staticDelete: string; confirmDelete: string; confirmBatchDelete: string } } }
      }
      abstract class Roles extends RoutedListComponent<{ pi: number }, RoleRow> { ${batch} }
      declare const editItem: TypedDocumentNode<{ editItem?: { id: string } }, {
        request: { id: string; name?: string; description?: string | null }
      }>;
      ${fields}
      abstract class Editor extends RoutedEditComponent<{ id: string }, { id: string }, FormValue> { ${action} }
    `;
    const file = path.join(srcRoot, "readme-consumer.ts");
    const options = { strict: true, skipLibCheck: true, noEmit: true, types: [], target: ts.ScriptTarget.ES2022,
      module: ts.ModuleKind.ESNext, moduleResolution: ts.ModuleResolutionKind.Bundler };
    const host = ts.createCompilerHost(options);
    const read = host.readFile;
    host.readFile = name => path.resolve(name) === file ? consumer : read(name);
    const program = ts.createProgram([file], options, host);
    const errors = ts.getPreEmitDiagnostics(program);
    assert.equal(errors.length, 0, ts.formatDiagnostics(errors, host));
  });

  it("RoutedComponent exposes reload / form / decode hooks", () => {
    const src = fs.readFileSync(path.join(__dirname, "base/routed.component.base.ts"), "utf8");
    assert.match(src, /handleRouteReload/);
    assert.match(src, /decodeQueryParam/);
    assert.match(src, /buildParamsForm/);
    assert.match(src, /beforeOnRouted/);
    assert.match(src, /afterOnRouted/);
    assert.match(src, /protected isEqualToDefault/);
    assert.match(src, /try \{[\s\S]*await this\.onRouted[\s\S]*\} finally \{[\s\S]*this\.loading\.set\(false\)/);
  });

  it("RoutedListComponent exposes table / batch hooks", () => {
    const src = fs.readFileSync(path.join(__dirname, "base/routed-list.component.base.ts"), "utf8");
    assert.match(src, /onTableCheckbox/);
    assert.match(src, /onTablePage/);
    assert.match(src, /onTableSort/);
    assert.match(src, /TypedDocumentNode/);
    assert.doesNotMatch(src, /buildBatchMutation|gql\(/);
    assert.match(src, /confirmBatch/);
  });

  it("RoutedEditComponent exposes dirty / confirm hooks", () => {
    const src = fs.readFileSync(path.join(__dirname, "base/routed-edit.component.base.ts"), "utf8");
    assert.match(src, /get dirty\(\)/);
    assert.match(src, /onSaved\(\)/);
    assert.match(src, /canLeave/);
  });

  it("ModalComponentBase exposes afterClose", () => {
    const src = fs.readFileSync(path.join(__dirname, "base/modal.component.base.ts"), "utf8");
    assert.match(src, /afterClose/);
    assert.match(src, /inject\(NzModalRef\)/);
  });

  it("TreeTableComponentBase exposes node accessors", () => {
    const src = fs.readFileSync(path.join(__dirname, "base/tree-table.component.base.ts"), "utf8");
    assert.match(src, /getNodeKey/);
    assert.match(src, /getNodeChildren/);
    assert.match(src, /GEEX_I18N/);
  });
});
