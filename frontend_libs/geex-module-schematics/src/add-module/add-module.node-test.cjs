const { describe, it } = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const { HostTree } = require("@angular-devkit/schematics");
const { SchematicTestRunner } = require("@angular-devkit/schematics/testing");
const { toCamelAlias } = require("./index.js");
const { version } = require("../../package.json");
const vm = require("node:vm");
const ts = require("typescript");

const collectionPath = path.join(__dirname, "../collection.json");

describe("generated attachment upload flows", () => {
  async function createUpload(kind, outcome, options = {}) {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = await runner.runSchematic("add-module", { name: "blob-storage", path: "src/app/modules" }, createAppTree());
    const widget = kind === "widget";
    const source = tree.read(`src/app/modules/blob-storage/${widget ? "widgets/upload/geex-upload.widget.ts" :
      "components/upload/geex-upload.component.ts"}`).toString("utf8");
    assert.match(source, /import \{ attachBlob \} from "@geexcode\/geex-extensions-blob-storage"/);
    const file = ts.createSourceFile("upload.ts", source, ts.ScriptTarget.Latest, true);
    const memberName = widget ? "ngOnInit" : "uploadGeexBlobObject";
    const callback = file.statements.find(ts.isClassDeclaration).members.find(member => member.name?.getText(file) === memberName);
    assert.ok(callback, memberName);
    const calls = [], subscription = {}, empty = {};
    const storage = { defaultStorageType: "Db" };
    const context = {
      Blob, Subscription: { EMPTY: empty }, geex: { blobStorage: storage }, GEEX_I18N: {},
      toBool: (value, fallback) => value == null ? fallback : !!value,
      attachBlob: (...args) => {
        calls.push(args);
        return { subscribe: observer => {
          if (outcome instanceof Error) observer.error(outcome);
          else observer.next(outcome);
          return subscription;
        } };
      },
    };
    const code = ts.transpile(`class Upload { ${callback.getText(file)} }\nglobalThis.Upload = Upload;`, { target: ts.ScriptTarget.ES2022 });
    vm.runInNewContext(code, context);
    const instance = new context.Upload();
    let upload;
    if (widget) {
      instance.ui = options;
      instance.injector = { get: () => ({ BlobStorage: { uploadClick: "Upload" } }) };
      instance.ngOnInit();
      upload = instance.ui.customRequest;
    } else {
      instance.blobStorage = storage;
      instance.storageType = options.storageType;
      upload = instance.uploadGeexBlobObject;
    }
    return { upload, calls, subscription, empty, storage };
  }

  for (const kind of ["widget", "component"]) {
    it(`${kind} forwards transformed content and completes with the selected Blob`, async () => {
      const selected = { id: "existing", url: "/files?fileId=existing" };
      const probe = await createUpload(kind, selected, { storageType: "FileSystem" });
      const original = { name: "original.png" }, transformed = new Blob(["transformed"], { type: "image/png" });
      const progress = [], completions = [];
      const returned = probe.upload({ file: original, postFile: transformed,
        onProgress: value => progress.push(value.percent), onSuccess: (...args) => completions.push(args) });
      assert.equal(returned, probe.subscription);
      assert.deepEqual(probe.calls, [[probe.storage, transformed, "original.png", "FileSystem"]]);
      assert.deepEqual(completions, [[selected, original, null]]);
      assert.deepEqual(progress, [], "completion must not emit artificial progress before NzUpload tracks the file");
    });

    it(`${kind} uses module storage defaults and forwards lookup or upload errors`, async () => {
      const failure = new Error("lookup failed");
      const probe = await createUpload(kind, failure);
      const file = { name: "file.txt" }, failures = [];
      probe.upload({ file, postFile: new Blob(["file"]), onError: (...args) => failures.push(args),
        onSuccess: () => assert.fail("failed upload completed") });
      assert.equal(probe.calls[0][3], "Db");
      assert.deepEqual(failures, [[failure, file]]);
    });

    it(`${kind} does not invoke attachment logic for unsupported postFile values`, async () => {
      const probe = await createUpload(kind, {});
      assert.equal(probe.upload({ file: { name: "file.txt" }, postFile: "data:" }), probe.empty);
      assert.equal(probe.calls.length, 0);
    });
  }

  it("preserves an application-supplied widget customRequest", async () => {
    const customRequest = () => {};
    const probe = await createUpload("widget", {}, { customRequest });
    assert.equal(probe.upload, customRequest);
    assert.equal(probe.calls.length, 0);
  });
});

describe("generated upload component removal", () => {
  for (const decision of [undefined, false, true, "failed"]) {
    it(`only deletes the resource for explicit true (decision: ${decision})`, async () => {
      const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
      const tree = await runner.runSchematic("add-module", { name: "blob-storage", path: "src/app/modules" }, createAppTree());
      const source = tree.read("src/app/modules/blob-storage/components/upload/geex-upload.component.ts").toString("utf8");
      const callback = source.slice(source.indexOf("  handleRemove ="), source.indexOf("  handlePreview ="))
        .replace("(file: NzUploadFile): Observable<boolean>", "(file)");
      const deletions = [];
      const storage = { defaultStorageType: "Db", delete: async request => {
        if (decision === "failed") throw new Error("not confirmed");
        deletions.push(request);
      } };
      const context = { geex: { blobStorage: storage }, from: promise => promise };
      vm.runInNewContext(`class Upload { ${callback} }\nglobalThis.Upload = Upload;`, context);
      const instance = new context.Upload();
      instance.blobStorage = storage;
      instance.fileList = [{ uid: "shared" }, { uid: "other" }];
      instance.pureValue = files => files.map(file => file.uid);
      instance.onChange = value => { instance.value = value; };
      instance.deleteRemoteFile = decision === undefined ? undefined : { firstValuePromise: async () => decision === "failed" || decision };
      assert.equal(await instance.handleRemove({ uid: "shared" }), decision !== "failed");
      if (decision === "failed") {
        assert.equal(instance.fileList.length, 2);
        assert.equal(instance.value, undefined);
        return;
      }
      assert.deepEqual(Array.from(instance.value), ["other"]);
      assert.equal(deletions.length, decision === true ? 1 : 0);
    });
  }
});

describe("generated upload widget removal", () => {
  async function removeWith(deleteDecision) {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = await runner.runSchematic("add-module", { name: "blob-storage", path: "src/app/modules" }, createAppTree());
    const source = tree.read("src/app/modules/blob-storage/widgets/upload/geex-upload.widget.ts").toString("utf8");
    const callback = source.slice(source.indexOf("  handleRemove ="), source.indexOf("  handlePreview ="))
      .replace(/\(file:\s*NzUploadFile\):\s*Observable<boolean>/, "(file)");
    assert.match(callback, /handleRemove/);
    const code = `class Widget { ${callback} }\nglobalThis.Widget = Widget;`;
    const deletions = [];
    const context = { from: promise => promise, geex: { blobStorage: { delete: async value => deletions.push(value) } } };
    vm.runInNewContext(code, context);
    const instance = new context.Widget();
    instance.fileList = [{ uid: "shared" }, { uid: "other" }];
    instance.ui = { storageType: "Db", deleteRemoteFile: deleteDecision === undefined ? undefined :
      { firstValuePromise: async () => deleteDecision } };
    instance._setValue = files => { instance.value = files.map(file => file.uid); };
    assert.equal(await instance.handleRemove({ uid: "shared" }), true);
    assert.deepEqual(Array.from(instance.value), ["other"]);
    return JSON.parse(JSON.stringify(deletions));
  }

  it("ordinary removal only unbinds the current field", async () => {
    assert.deepEqual(await removeWith(undefined), []);
  });

  it("false or empty deletion decisions preserve the shared resource", async () => {
    assert.deepEqual(await removeWith(false), []);
    assert.deepEqual(await removeWith(null), []);
  });

  it("an explicit true decision still invokes resource deletion", async () => {
    assert.deepEqual(await removeWith(true), [{ ids: ["shared"] }]);
  });
});

for (const [name, error] of [["dashboard", /route.*\/dashboard/i], ["common", /i18n.*Common/]]) {
  it("checks the host before installing the blank source module " + name, async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = createAppTree();
    tree.create("src/app/app.routes.ts", 'export const routes = [{ path: "dashboard", redirectTo: "me" }];');
    tree.create("src/app/modules/core/i18n/en-US/index.ts", 'export default { Common: common };');
    const before = tree.actions.length;
    await assert.rejects(runner.runSchematic("add-module", { name, path: "src/app/modules" }, tree), error);
    assert.equal(tree.actions.length, before);
    assert.equal(tree.exists("src/app/modules/" + name + "/index.ts"), false);
  });
}

function createAppTree() {
  const tree = new HostTree();
  tree.create(
    "src/app/modules/module-registry.ts",
    `import * as exception from "./exception";
export const installedModules = {
  auth,
  exception,
} as const;
export const authenticatedModuleChildren: Routes = [
];
export const defaultMenus: Menu[] = [
  {
    children: [...identity.menuContribution, ...settings.menuContribution, ...tenant.menuContribution],
  },
];
export const moduleI18nZhCN = {
};
export const moduleI18nEnUS = {
};
`,
  );
  return tree;
}

describe("add-module schematic", () => {
  it("rejects unavailable namespace bindings in the current host before registering files", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const file = "src/app/modules/module-registry.ts";
    for (const name of ["default", "await", "default-menus", "locale", "pick-module-i18n", "widget", "theme"]) {
      const tree = createAppTree();
      const source = `import theme, { Widget as widget } from "./shared";
${tree.readText(file)}
function pickModuleI18n(locale) { return {}; }`;
      tree.overwrite(file, source);
      await assert.rejects(runner.runSchematic("add-module", { name }, tree), /namespace import|conflicting binding/);
      assert.equal(tree.readText(file), source);
      assert.equal(tree.exists(".geex/modules.json"), false);
      assert.equal(tree.exists(`src/app/modules/${name}/index.ts`), false);
    }
    const otherHost = await runner.runSchematic("add-module", { name: "locale" }, createAppTree());
    assert.match(otherHost.readText(file), /import \* as locale from/);
  });

  it("protects customized overlay files when the module entry point is missing", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = createAppTree();
    const registry = "src/app/modules/module-registry.ts";
    const source = tree.readText(registry);
    const labels = "src/app/modules/identity/i18n/zh-CN.ts";
    const local = "export default { title: 'Custom' };";
    tree.create(labels, local);
    await assert.rejects(runner.runSchematic("add-module", { name: "identity" }, tree), /zh-CN\.ts/);
    assert.equal(tree.readText(labels), local);
    assert.equal(tree.readText(registry), source);
    assert.equal(tree.exists(".geex/modules.json"), false);
    assert.equal(tree.exists("src/app/modules/identity/index.ts"), false);

    const forced = await runner.runSchematic("add-module", { name: "identity", overwrite: true }, tree);
    assert.notEqual(forced.readText(labels), local);
    assert.equal(forced.exists("src/app/modules/identity/index.ts"), true);
  });

  for (const [name, related] of Object.entries({
    "blob-storage": [],
    identity: ["authentication", "favorites", "messaging"],
    messaging: ["authentication"],
  })) {
    it(`uses the host version for ${name} and its required packages`, async () => {
      const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
      const app = createAppTree();
      app.create("package.json", JSON.stringify({ dependencies: { "@geexcode/geex-angular": "11.0.0" } }));
      const added = await runner.runSchematic("add-module", { name, path: "src/app/modules" }, app);
      const deps = JSON.parse(added.readText("package.json")).dependencies;
      for (const dependency of [name, ...related]) {
        assert.equal(deps["@geexcode/geex-extensions-" + dependency], "11.0.0");
      }
      assert.equal(deps["@geexcode/geex-extensions-payments"], undefined);
    });
  }

  it("installs favorites translations and dependency without a route or menu", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const appTree = createAppTree();
    appTree.create("package.json", JSON.stringify({ dependencies: { retained: "1.0.0" } }));
    const tree = await runner.runSchematic("add-module", { name: "favorites", path: "src/app/modules" }, appTree);
    const registry = tree.read("src/app/modules/module-registry.ts").toString("utf8");
    assert.match(registry, /Favorites: favorites\.i18n\["zh-CN"\]/);
    assert.doesNotMatch(registry, /path: "favorites"|favorites\.menuContribution/);
    assert.equal(tree.files.some(file => /favorites.*routes/.test(file)), false);
    const manifest = JSON.parse(tree.read("package.json").toString("utf8"));
    assert.equal(manifest.dependencies["@geexcode/geex-extensions-favorites"], version);
    assert.equal(manifest.dependencies.retained, "1.0.0");
  });

  it("preserves the host's explicit favorites dependency in each manifest section", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    for (const section of ["dependencies", "devDependencies", "optionalDependencies", "peerDependencies"]) {
      const app = createAppTree();
      const manifest = { [section]: { "@geexcode/geex-extensions-favorites": "file:../favorites" } };
      app.create("package.json", JSON.stringify(manifest));
      const tree = await runner.runSchematic("add-module", { name: "favorites", path: "src/app/modules" }, app);
      assert.deepEqual(JSON.parse(tree.read("package.json").toString("utf8")), manifest);
    }
  });

  it("updates the current registry's shared locale factory", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = createAppTree();
    tree.overwrite("src/app/modules/module-registry.ts", `export const installedModules = {\n} as const;
function pickModuleI18n(locale) { return {\n}; }
export const moduleI18nZhCN = pickModuleI18n("zh-CN");`);
    const generated = await runner.runSchematic("add-module", { name: "favorites", path: "src/app/modules" }, tree);
    assert.match(generated.read("src/app/modules/module-registry.ts").toString("utf8"), /Favorites: favorites\.i18n\[locale\]/);
  });

  it("repairs a partial registration in the correct multiline menu exactly once", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const path = "src/app/modules/module-registry.ts";
    const app = createAppTree();
    app.overwrite(path, `import * as tasks from './tasking';
export const installedModules = { tasks } as const;
export const authenticatedModuleChildren: Routes = [];
export const defaultMenus: Menu[] = [
  { children: [...examples.menuContribution] },
  {
    i18n: 'Common.menu.systemConfig',
    children: [
      ...settings.menuContribution, // keep this comment
      ...identity.menuContribution
    ]
  }
];
function pickModuleI18n(language) { return { Settings: settings.i18n[language] }; }`);
    const options = { name: "tasking", path: "src/app/modules", force: true };
    const first = await runner.runSchematic("add-module", options, app);
    const registered = first.readText(path);
    assert.match(registered, /systemConfig[\s\S]*keep this comment[\s\S]*identity\.menuContribution,\s*\.\.\.tasks\.menuContribution,/);
    assert.match(registered, /path: "tasking"/);
    assert.match(registered, /Tasking: tasks\.i18n\[language\]/);
    const second = await runner.runSchematic("add-module", options, first);
    assert.equal(second.readText(path), registered);
  });

  it("reports an unrecognized menu before creating module files", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = createAppTree();
    const path = "src/app/modules/module-registry.ts";
    const unchanged = tree.readText(path).replace("identity.menuContribution", "examples.menuContribution");
    tree.overwrite(path, unchanged);
    await assert.rejects(() => runner.runSchematic("add-module", { name: "tasking" }, tree), /defaultMenus/);
    assert.equal(tree.exists("src/app/modules/tasking/index.ts"), false);
    assert.equal(tree.readText(path), unchanged);
  });

  it("computes camel aliases for module names", () => {
    assert.equal(toCamelAlias("settings"), "settings");
    assert.equal(toCamelAlias("geex-mod-geex"), "geexModGeex");
  });

  it("adds the module import when the registry has no exception import", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const appTree = createAppTree();
    const registryPath = "src/app/modules/module-registry.ts";
    appTree.overwrite(
      registryPath,
      appTree.read(registryPath).toString("utf8").replace('import * as exception from "./exception";\n', ""),
    );

    const tree = await runner.runSchematic("add-module", { name: "blob-storage", path: "src/app/modules" }, appTree);
    const registry = tree.read(registryPath).toString("utf8");
    assert.match(registry, /import \* as blobStorage from "\.\/blob-storage";/);
    assert.match(registry, /BlobStorage: blobStorage\.i18n\["zh-CN"\]/);
    assert.match(registry, /BlobStorage: blobStorage\.i18n\["en-US"\]/);
  });

  it("registers a custom installation relative to the registry and preserves it on repeat", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const options = { name: "purchases", path: "src/app/plugins" };
    const tree = await runner.runSchematic("add-module", options, createAppTree());
    const file = "src/app/modules/module-registry.ts";
    const registry = tree.readText(file);
    assert.ok(registry.includes('import * as purchases from "../plugins/purchases"'));
    assert.ok(registry.includes('import("../plugins/purchases/purchases.routes")'));
    assert.equal(tree.exists("src/app/plugins/purchases/purchases.routes.ts"), true);
    const manifest = JSON.parse(tree.readText(".geex/modules.json"));
    assert.equal(manifest.modules.purchases.path, "src/app/plugins/purchases");
    const again = await runner.runSchematic("add-module", { ...options, overwrite: true }, tree);
    assert.equal(again.readText(file), registry);
    await assert.rejects(runner.runSchematic("add-module", { name: "purchases" }, again), /module-registry\.ts/);
    assert.equal(again.readText(file), registry);
  });

  it("installs blank fallback and preserves unrelated manifest data", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const appTree = createAppTree();
    appTree.create(
      ".geex/modules.json",
      JSON.stringify({ custom: { keep: true }, modules: { existing: { template: "identity" } } }),
    );

    const tree = await runner.runSchematic("add-module", { name: "demo-mod", path: "src/app/modules" }, appTree);
    assert.equal(tree.exists("src/app/modules/demo-mod/index.ts"), true);
    assert.equal(tree.exists("src/app/modules/demo-mod/demo-mod.routes.ts"), true);
    assert.equal(tree.exists(".geex/modules.json"), true);
    assert.equal(tree.exists("src/app/modules/demo-mod/widgets"), false);
    const manifest = JSON.parse(tree.read(".geex/modules.json").toString("utf8"));
    assert.deepEqual(manifest.custom, { keep: true });
    assert.deepEqual(manifest.modules.existing, { template: "identity" });
    assert.equal(manifest.modules["demo-mod"].template, "blank");
    assert.equal(manifest.modules["demo-mod"].templateVersion, version);

    const registry = tree.read("src/app/modules/module-registry.ts").toString("utf8");
    assert.match(registry, /import \* as demoMod from "\.\/demo-mod"/);
    assert.match(registry, /path: "demo-mod"/);

    await assert.rejects(
      () => runner.runSchematic("add-module", { name: "demo-mod", path: "src/app/modules" }, tree),
      /already exists/,
    );
  });

  for (const [name, expectedFiles] of Object.entries({
    identity: [
      "identity.routes.ts",
      "widgets/org-tree/org-tree-select.widget.ts",
      "pages/user/list.page.ts",
      "pages/user/edit.page.ts",
      "pages/role/edit.page.ts",
      "pages/user/user.routes.ts",
      "graphql/user.operations.gql.ts",
      "components/modals/add-user-modal.component.ts",
      "components/modals/org-edit-modal.component.ts",
    ],
    messaging: ["messaging.routes.ts", "pages/admin-messages-list.page.ts"],
    "blob-storage": [
      "blob-storage.routes.ts",
      "pages/list/list.page.ts",
      "pages/edit/edit.page.ts",
      "components/upload/blob-upload.ts",
      "components/upload/geex-upload.component.ts",
      "widgets/upload/geex-upload.widget.ts",
    ],
    "backups": ["backups.routes.ts", "backups.menu.ts", "pages/list.page.ts", "pages/list.page.html", "i18n/zh-CN.ts"],
    "approval-flows": [
      "approval-flows.routes.ts",
      "graphql/operations.gql.ts",
      "pages/edit/edit.page.ts",
      "components/approve/approve-button.component.ts",
      "widgets/approve/common-options.ts",
    ],
    mocking: [
      "mocking.routes.ts",
      "mocking.menu.ts",
      "pages/mocking-home.page.ts",
      "pages/mock-wechat-authorize.page.ts",
    ],
    authentication: ["authentication.routes.ts", "pages/login.page.ts"],
    settings: ["settings.routes.ts", "pages/setting-list.page.ts", "graphql/operations.gql.ts"],
    "multi-tenant": ["multi-tenant.routes.ts", "pages/tenant-list.page.ts", "components/tenant-switcher/tenant-switcher.component.ts"],
  })) {
    it(`merges the ${name} overlay without duplicate path segments`, async () => {
      const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
      const tree = await runner.runSchematic("add-module", { name, path: "custom/modules" }, createAppTree());
      for (const relativePath of expectedFiles) {
        assert.equal(tree.exists(`custom/modules/${name}/${relativePath}`), true, relativePath);
      }
      assert.equal(tree.files.some(file => /widgets\/([^/]+)\/\1\//.test(file)), false);
      const manifest = JSON.parse(tree.read(".geex/modules.json").toString("utf8"));
      assert.equal(manifest.modules[name].template, name);
      assert.equal(manifest.modules[name].path, `custom/modules/${name}`);
      assert.equal(manifest.modules[name].templateVersion, version);
      assert.ok(Date.parse(manifest.modules[name].installedAt));
      const registry = tree.read("src/app/modules/module-registry.ts").toString("utf8");
      assert.match(registry, new RegExp(`\\s${toCamelAlias(name)},`));
    });
  }
});

it("opens the generated background job history in a dismissible modal", async () => {
  const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
  const tree = await runner.runSchematic("add-module", { name: "background-job", path: "src/app/modules" }, createAppTree());
  const html = tree.read("src/app/modules/background-job/pages/job-state-list.page.html").toString("utf8");
  const source = tree.read("src/app/modules/background-job/pages/job-state-list.page.ts").toString("utf8");
  assert.doesNotMatch(source, /index: "jobName"[^}]*className: "text-center"/);
  assert.match(source, /index: "cron"[^}]*className: "text-center"/);
  assert.match(source, /index: "isSuccess"[^}]*className: "text-center"/);
  assert.doesNotMatch(source, /index: "message"[^}]*className: "text-center"/);
  const modal = html.match(/<nz-modal\b[\s\S]*?<\/nz-modal>/)?.[0];
  assert.ok(modal, "missing execution history modal");
  assert.match(modal, /\(nzOnCancel\)/);
  assert.match(modal, /\*nzModalContent[\s\S]*historyColumns\(\)[\s\S]*item\.message/);
  assert.doesNotMatch(html.replace(modal, ""), /historyColumns\(\)/);
});

describe("generated tenant availability actions", () => {
  it("sends explicit targets on stale rows and confirms false only for disable", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = await runner.runSchematic("add-module", { name: "multi-tenant", path: "src/app/modules" }, createAppTree());
    const read = file => tree.read("src/app/modules/multi-tenant/" + file).toString("utf8");
    const { parse, print } = require("graphql");
    const operation = parse(read("graphql/operations.gql")).definitions.find(d => d.name?.value === "setTenantAvailability");
    assert.ok(operation);
    assert.match(print(operation), /\$isEnabled: Boolean!/);
    assert.match(print(operation), /\$version: String!/);
    assert.match(print(operation), /request: \{code: \$code, isEnabled: \$isEnabled, version: \$version\}/);

    const ts = require("typescript");
    const source = read("pages/tenant-list.page.ts");
    const { outputText } = ts.transpileModule(source.slice(source.indexOf("export class TenantListComponent")), {
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
    });
    const preview = read("components/tenant-availability/tenant-availability.component.ts");
    const compiled = ts.transpileModule(preview.slice(preview.indexOf("export class TenantAvailabilityComponent")), {
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
    });
    const context = {
      exports: {}, RoutedListComponent: class {}, ModalComponentBase: class {}, computed: value => value,
      firstValueFrom: source => source, setTenantAvailability: operation,
    };
    vm.runInNewContext(compiled.outputText, context);
    vm.runInNewContext(outputText, context);
    const page = new context.exports.TenantListComponent();
    const actions = { disable: "disable", enable: "enable" };
    const targets = [];
    let refreshes = 0, successes = 0;
    Object.assign(page, {
      I18N: { MultiTenant: { list: {} }, Common: { action: actions, list: {}, message: {} } },
      AppPermission: { multiTenant_mutation_editTenant: "edit" },
      modal: { create: async (type, data) => {
        assert.equal(type, context.exports.TenantAvailabilityComponent);
        let confirmed = false;
        const dialog = Object.assign(Object.create(type.prototype), data, {
          impact: () => undefined,
          fetching: () => false,
          success: () => { confirmed = true; },
          mutation: { pending: () => false, run: async (document, variables, confirm) => {
            assert.equal(document, operation);
            assert.equal(variables.code, "acme");
            assert.equal(variables.version, "reviewed");
            targets.push(variables.isEnabled);
            assert.equal(confirm({ setTenantAvailability: !variables.isEnabled }), false);
            return confirm({ setTenantAvailability: variables.isEnabled });
          } },
        });
        await dialog.submit();
        assert.equal(confirmed, false);
        dialog.impact = () => ({ isEnabled: data.isEnabled, version: "no-op" });
        await dialog.submit();
        assert.equal(confirmed, false);
        dialog.impact = () => ({ code: "acme", name: "Current", isEnabled: !data.isEnabled, version: "reviewed" });
        if (!data.tenant.cancel) await dialog.submit();
        return confirmed;
      } },
      refresh: () => refreshes++,
      msgSrv: { success: () => successes++ },
    });
    const buttons = page.columns().find(column => column.buttons).buttons;
    for (const [name, isEnabled] of [["disable", true], ["enable", false]]) {
      const button = buttons.find(b => b.text === name);
      assert.equal(button.acl, "edit");
      const row = { code: "acme", isEnabled };
      assert.equal(button.iif(row), true);
      assert.equal(button.iif({ ...row, isEnabled: !isEnabled }), false);
      await button.click({ ...row, cancel: true });
      await button.click(row);
      await button.click(row);
    }
    assert.deepEqual(targets, [false, false, true, true]);
    assert.equal(refreshes, 4);
    assert.equal(successes, 4);
  });
});

describe("built-in list layouts", () => {
  it("keeps identity list identifiers and history values readable after installation", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = await runner.runSchematic("add-module", { name: "identity" }, createAppTree());
    const read = name => tree.readText("src/app/modules/identity/" + name);
    assert.match(read("pages/user/list.page.ts"), /index: "id", fixed: "left"/);
    const history = read("components/modals/user-history-modal.component.ts");
    assert.match(history, /nzTableLayout="fixed".*\[nzScroll\]/);
    assert.match(history, /nzWidth="168px" nzLeft>.*occurredAt/);
    const tables = tree.files.filter(file => file.startsWith("/src/app/modules/identity/") && /\.(ts|html)$/.test(file))
      .flatMap(file => [...tree.readText(file).matchAll(/<nz-table\s[\s\S]*?<\/thead>/g)]);
    assert.ok(tables.length > 0);
    for (const [table] of tables) {
      const widths = [...table.matchAll(/<th\s[^>]*?nzWidth="(\d+)px"/g)].map(match => Number(match[1]));
      assert.equal(widths.length, table.match(/<th\s/g).length, "Every column can shrink back to its declared width");
      assert.ok(table.includes("x: '" + widths.reduce((total, width) => total + width, 0) + "px'"));
    }
    for (const value of ["before", "after"]) {
      assert.ok(history.includes(`nzEllipsis nz-tooltip [nzTooltipTitle]="${value}"`));
      assert.ok(history.includes(`change.${value}.join`));
    }
  });

  for (const [name, views] of Object.entries({
    messaging: { "unread-list.page.html": /selectedActions[\s\S]*markRead\(\)/ },
    mocking: {
      "mocking-sms.page.ts": /selectedActions[\s\S]*batchDelete\(\)/,
      "mocking-wechat-profiles.page.ts": /#headerAction[\s\S]*create\(\)/,
    },
    backups: { "list.page.html": /tableSummary[\s\S]*<st\s/ },
  })) {
    it(`installs ${name} lists with the shared toolbar and their own actions`, async () => {
      const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
      const tree = await runner.runSchematic("add-module", { name, path: "custom/modules" }, createAppTree());
      for (const [file, content] of Object.entries(views)) {
        const view = tree.read(`custom/modules/${name}/pages/${file}`).toString("utf8");
        const layout = view.match(/<list-page-layout\b[\s\S]*?<\/list-page-layout>/)?.[0];
        assert.ok(layout, file);
        assert.match(layout, /\(refresh\)=/, file);
        assert.match(layout, /\[selection\]="selection"/, file);
        assert.match(layout, /\[columns\]=/, file);
        assert.match(layout, content, file);
      }
    });
  }
});

describe("built-in module menus", () => {
  const fs = require("node:fs");
  const extensions = path.join(__dirname, "../../files/extensions");
  it("keeps only independent destinations in the sidebar, once per link", () => {
    const links = fs.readdirSync(extensions, { recursive: true })
      .filter(file => file.endsWith(".menu.ts"))
      .flatMap(file => [...fs.readFileSync(path.join(extensions, file), "utf8").matchAll(/\blink:\s*["']([^"']+)["']/g)].map(match => match[1]));
    assert.deepEqual(links.sort(), [
      "/approval-flows", "/approval-flows/inbox", "/approval-flows/tags",
      "/audit-logs", "/background-job", "/blob-storage", "/backups",
      "/identity/me", "/identity/org", "/identity/role", "/identity/user",
      "/messaging/admin", "/messaging/unread", "/mocking", "/multi-tenant", "/payments", "/settings",
    ].sort());
  });

  it("registers a single list link for a newly generated module", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = await runner.runSchematic("add-module", { name: "tasks", path: "src/app/modules" }, createAppTree());
    const menu = tree.readText("src/app/modules/tasks/tasks.menu.ts");
    assert.deepEqual([...menu.matchAll(/\blink:\s*["']([^"']+)["']/g)].map(match => match[1]), ["/tasks"]);
  });
});

describe("audit log list actions", () => {
  it("projects the authorized delete action into the list toolbar and confirms the exact count", () => {
    const fs = require("node:fs");
    const file = path.join(__dirname, "../../files/extensions/audit-logs/pages/audit-logs-list.page");
    const view = fs.readFileSync(file + ".html", "utf8");
    assert.match(view, /<ng-container selectedActions>[\s\S]*can\(AppPermission\.AuditLogs_mutation_deleteAuditLogs\)[\s\S]*batchDelete\(\)/);
    const page = fs.readFileSync(file + ".ts", "utf8");
    assert.match(page, /batchOperation\([\s\S]*documents\.deleteAuditLogs[\s\S]*Number\(data\.deleteAuditLogs\) === count/);
  });
});
