const { describe, it } = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const ts = require("typescript");
const { HostTree } = require("@angular-devkit/schematics");
const { SchematicTestRunner } = require("@angular-devkit/schematics/testing");

const collectionPath = path.join(__dirname, "../collection.json");

async function addModule(name) {
  const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
  const tree = new HostTree();
  return {
    runner,
    tree: await runner.runSchematic("add-module", { name, path: "src/app/modules" }, tree),
  };
}

describe("sync-module schematic", () => {
  for (const action of ["add", "sync"]) {
    it(`${action} resolves local imports across installation roots and shared GraphQL types`, async () => {
      const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
      let tree = new HostTree();
      const root = "src/app/plugins/account";
      tree.create("src/app/shared/graphql/schema.gql.ts", "export {};");
      tree.create("src/app/shared/graphql/fragments.gql.ts", "export {};");
      for (const [name, destination] of [
        ["multi-tenant", "src/app/plugins"], ["authentication", "src\\app\\login"],
        ["blob-storage", "src/app/files"], ["identity", root], ["approval-flows", "src/app/modules"],
      ]) {
        tree = await runner.runSchematic("add-module", { name, path: destination }, tree);
      }
      if (action === "sync") {
        const entry = root + "/identity";
        const manifest = JSON.parse(tree.readText(".geex/modules.json"));
        manifest.modules.people = manifest.modules.identity;
        delete manifest.modules.identity;
        tree.overwrite(".geex/modules.json", JSON.stringify(manifest));
        tree.delete(entry + "/pages/user/edit.page.ts");
        tree = await runner.runSchematic("sync-module", { all: true }, tree);
        assert.ok(tree.exists(entry + "/pages/user/edit.page.ts"));
      }

      const host = {
        fileExists: file => tree.exists(file),
        readFile: file => tree.exists(file) ? tree.readText(file) : undefined,
      };
      const options = {
        baseUrl: "/", paths: { "@/modules/*": ["src/app/modules/*"] },
        moduleResolution: ts.ModuleResolutionKind.Bundler,
      };
      const missing = [];
      for (const file of tree.files.filter(p => p.endsWith(".ts"))) {
        for (const { fileName } of ts.preProcessFile(tree.readText(file)).importedFiles) {
          if (!fileName.startsWith("@/modules/") && !fileName.startsWith(".")) continue;
          const match = ts.resolveModuleName(fileName, file, options, host).resolvedModule;
          if (!match) missing.push(file + " cannot resolve " + fileName);
        }
      }
      assert.deepEqual(missing, []);
    });
  }

  it("uses the recorded template for dependencies and requires an unambiguous installation", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const tree = new HostTree();
    const modules = { files: { template: "blob-storage", path: "src/app/assets/files" } };
    const file = ".geex/modules.json";
    const add = () => runner.runSchematic("add-module", { name: "approval-flows" }, tree);
    const form = "src/app/modules/approval-flows/components/dynamic-form/dynamic-form.component.ts";
    tree.create(file, JSON.stringify({ modules }));
    assert.match((await add()).readText(form), /assets\/files\/components\/upload/);
    modules.archives = { template: "blob-storage", path: "src/app/archives" };
    tree.overwrite(file, JSON.stringify({ modules }));
    await assert.rejects(add, /Multiple installations of 'blob-storage'/);
    assert.equal(tree.exists(form), false);
    modules["blob-storage"] = modules.files;
    tree.overwrite(file, JSON.stringify({ modules }));
    assert.match((await add()).readText(form), /assets\/files\/components\/upload/);
  });

  it("requires an installed module and its manifest", async () => {
    const runner = new SchematicTestRunner("geex-module-schematics", collectionPath);
    const empty = new HostTree();
    await assert.rejects(
      () => runner.runSchematic("sync-module", { name: "missing", path: "src/app/modules" }, empty),
      /not found/,
    );

    const appTree = new HostTree();
    appTree.create("src/app/modules/demo-mod/index.ts", "export const keep = true;\n");
    await assert.rejects(
      () => runner.runSchematic("sync-module", { name: "demo-mod", path: "src/app/modules" }, appTree),
      /manifest not found/,
    );
  });

  for (const [name, ownedFile] of Object.entries({
    identity: "pages/user/list.page.ts",
    messaging: "pages/admin-messages-list.page.ts",
    "blob-storage": "widgets/upload/geex-upload.widget.ts",
    "backups": "pages/list.page.ts",
    "approval-flows": "pages/edit/edit.page.html",
    mocking: "pages/mocking-home.page.ts",
    authentication: "pages/login.page.ts",
    settings: "graphql/operations.gql",
    "multi-tenant": "pages/tenant-list.page.ts",
  })) {
    it(`restores missing ${name} overlay files and preserves modified files by default`, async () => {
      const { runner, tree: installed } = await addModule(name);
      const root = `src/app/modules/${name}`;
      const modifiedPath = `${root}/index.ts`;
      const missingPath = `${root}/${ownedFile}`;
      assert.equal(installed.exists(modifiedPath), true, `${name} overlay must ship index.ts`);
      installed.overwrite(modifiedPath, "export const userModified = true;\n");
      installed.delete(missingPath);

      const synced = await runner.runSchematic("sync-module", { name, path: "src/app/modules" }, installed);
      assert.equal(synced.exists(missingPath), true);
      assert.equal(synced.read(modifiedPath).toString("utf8"), "export const userModified = true;\n");
    });
  }

  it("force overwrites template-owned files while preserving unrelated files and installedAt", async () => {
    const { runner, tree: installed } = await addModule("blob-storage");
    const root = "src/app/modules/blob-storage";
    const ownedPath = `${root}/pages/list/list.page.ts`;
    const unrelatedPath = `${root}/user-notes.ts`;
    installed.overwrite(ownedPath, "export const modified = true;\n");
    installed.create(unrelatedPath, "export const keep = true;\n");
    const beforeManifest = JSON.parse(installed.read(".geex/modules.json").toString("utf8"));
    const installedAt = beforeManifest.modules["blob-storage"].installedAt;

    const synced = await runner.runSchematic(
      "sync-module",
      { name: "blob-storage", path: "src/app/modules", force: true },
      installed,
    );
    assert.match(synced.read(ownedPath).toString("utf8"), /class BlobStorageListPage/);
    assert.equal(synced.read(unrelatedPath).toString("utf8"), "export const keep = true;\n");
    const afterManifest = JSON.parse(synced.read(".geex/modules.json").toString("utf8"));
    assert.equal(afterManifest.modules["blob-storage"].installedAt, installedAt);
    assert.equal(afterManifest.modules["blob-storage"].templateVersion, require("../../package.json").version);
    assert.ok(Date.parse(afterManifest.modules["blob-storage"].syncedAt));
  });

  it("requires an explicit sync target through the Schematic API", async () => {
    const { runner, tree } = await addModule("audit-logs");
    const source = "src/app/modules/audit-logs/index.ts";
    const original = tree.readText(source);
    tree.overwrite(source, "// custom logs");
    await assert.rejects(runner.runSchematic("sync-module", { force: true }, tree));
    assert.equal(tree.readText(source), "// custom logs");
    const synced = await runner.runSchematic("sync-module", { force: true, all: true }, tree);
    assert.equal(synced.readText(source), original);
  });

  it("syncs every recorded module when --all is set", async () => {
    const { runner, tree } = await addModule("blob-storage");
    const second = await runner.runSchematic("add-module", { name: "mocking", path: "src/app/modules" }, tree);
    second.delete("src/app/modules/blob-storage/pages/edit/edit.page.html");
    second.delete("src/app/modules/blob-storage/components/upload/blob-upload.ts");
    second.delete("src/app/modules/mocking/pages/mocking-home.page.ts");

    const synced = await runner.runSchematic("sync-module", { all: true, path: "src/app/modules" }, second);
    assert.equal(synced.exists("src/app/modules/blob-storage/pages/edit/edit.page.html"), true);
    assert.equal(synced.exists("src/app/modules/blob-storage/components/upload/blob-upload.ts"), true);
    assert.equal(synced.exists("src/app/modules/mocking/pages/mocking-home.page.ts"), true);
  });

  it("rejects missing and unknown templates before copying blank files, even with force", async () => {
    for (const template of ["tenant", "auth", undefined]) {
      const { runner, tree } = await addModule("multi-tenant");
      const manifest = JSON.parse(tree.readText(".geex/modules.json"));
      manifest.modules["multi-tenant"].template = template;
      tree.overwrite(".geex/modules.json", JSON.stringify(manifest));
      const before = tree.files.slice().sort();
      await assert.rejects(
        () => runner.runSchematic("sync-module", { all: true, force: true }, tree),
        /Unknown template.*multi-tenant.*modules.json/,
      );
      assert.deepEqual(tree.files.slice().sort(), before);
    }
  });

  it("uses the template recorded in the manifest", async () => {
    const { runner, tree: installed } = await addModule("custom-module");
    const manifest = JSON.parse(installed.read(".geex/modules.json").toString("utf8"));
    manifest.modules["custom-module"].template = "approval-flows";
    installed.overwrite(".geex/modules.json", `${JSON.stringify(manifest, null, 2)}\n`);

    const synced = await runner.runSchematic(
      "sync-module",
      { name: "custom-module", path: "src/app/modules", force: true },
      installed,
    );
    assert.equal(synced.exists("src/app/modules/custom-module/components/approve/approve-button.component.ts"), true);
  });

  it("does not re-apply blank scaffold onto overlay modules", async () => {
    const { runner, tree: installed } = await addModule("identity");
    assert.equal(installed.exists("src/app/modules/identity/pages/list/list.page.ts"), false);

    const synced = await runner.runSchematic(
      "sync-module",
      { name: "identity", path: "src/app/modules" },
      installed,
    );
    assert.equal(synced.exists("src/app/modules/identity/pages/list/list.page.ts"), false);
    assert.equal(synced.exists("src/app/modules/identity/widgets/org-tree/index.ts"), true);
  });
});
