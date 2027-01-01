import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { describe, it } from "node:test";
import { fileURLToPath } from "node:url";

import { buildInvocation, isExecutedAsCli, runCli } from "../bin/geex.mjs";

describe("geex CLI", () => {
  it("dispatches add and forwards name, path and force", () => {
    const invocation = buildInvocation(
      ["add", "blob-storage", "--path=custom/modules", "--force"],
      "C:\\package\\collection.json",
      { schematicsCli: "C:\\schematics.js" },
    );
    assert.equal(invocation.executable, process.execPath);
    assert.deepEqual(invocation.args, [
      "C:\\schematics.js",
      "C:\\package\\collection.json:add-module",
      "blob-storage",
      "--path=custom/modules",
      "--overwrite",
    ]);
  });

  it("dispatches sync and forwards split path and force arguments", () => {
    const invocation = buildInvocation(
      ["sync", "identity", "--path", "src/custom/modules", "--force=true"],
      "collection.json",
      { schematicsCli: "schematics.js" },
    );
    assert.deepEqual(invocation.args, [
      "schematics.js",
      "collection.json:sync-module",
      "identity",
      "--path",
      "src/custom/modules",
      "--overwrite",
    ]);
  });

  it("runs full-stack generation from the host root with a project-relative contract", () => {
    const root = path.resolve("host");
    const result = runCli(["generate", "contracts/item.json", "--dry-run"], {
      cwd: path.join(root, "client", "admin", "ClientApp"),
      collection: "collection.json", schematicsCli: "schematics.js",
      spawn(executable, args, options) {
        assert.equal(options.cwd, root);
        assert.deepEqual(args, ["schematics.js", "collection.json:generate", "contracts/item.json", "--dry-run"]);
        return { status: 0 };
      },
    });
    assert.equal(result, 0);
    assert.equal(buildInvocation(["generate", "contract.json", "--force"]).exitCode, 1);
  });

  for (const [args, selected] of [
    [["--name=logs", "--force"], ["logs"]],
    [["--name=logs"], ["logs"]],
    [["--name", "logs", "--force"], ["logs"]],
    [["logs", "--force"], ["logs"]],
    [["--force"], ["logs", "stars"]],
    [["--path", "src/elsewhere", "--force"], ["logs", "stars"]],
    [["--all", "--force"], ["logs", "stars"]],
    [["--name=", "--force"], []],
    [["", "--force"], []],
    [["--no-all", "--force"], []],
    [["--nmae=logs", "--force"], []],
    [["--name=unknown", "--force"], []],
    [["logs", "--all", "--force"], []],
    [["logs", "--name=stars", "--force"], []],
    [["logs", "--positional=stars", "--force"], []],
    [["logs", "stars", "--force"], []],
  ]) {
    it(`limits sync to the selected installations for ${JSON.stringify(args)}`, t => {
      const cwd = fs.mkdtempSync(path.join(os.tmpdir(), "geex-sync-"));
      t.after(() => fs.rmSync(cwd, { recursive: true, force: true }));
      const modules = {
        logs: { template: "audit-logs", path: "src/plugins/logs" },
        stars: { template: "favorites", path: "src/modules/stars" },
      };
      const pkg = path.join(cwd, "package.json");
      fs.writeFileSync(pkg, JSON.stringify({ dependencies: { "@geexcode/geex-angular": "11.0.0" } }));
      const manifest = path.join(cwd, ".geex/modules.json");
      fs.mkdirSync(path.dirname(manifest));
      fs.writeFileSync(manifest, JSON.stringify({ modules }));
      for (const [name, entry] of Object.entries(modules)) {
        fs.mkdirSync(path.join(cwd, entry.path), { recursive: true });
        fs.writeFileSync(path.join(cwd, entry.path, "index.ts"), "// custom " + name);
      }

      const cli = fileURLToPath(new URL("../bin/geex.mjs", import.meta.url));
      const result = spawnSync(process.execPath, [cli, "sync", ...args, "--no-dry-run"], {
        cwd, encoding: "utf8",
      });
      assert.ifError(result.error);
      assert.equal(result.status, selected.length ? 0 : 1, result.stdout + result.stderr);
      const saved = JSON.parse(fs.readFileSync(manifest, "utf8")).modules;
      const { dependencies } = JSON.parse(fs.readFileSync(pkg, "utf8"));
      const read = folder => fs.readFileSync(path.join(folder, "index.ts"), "utf8");
      for (const [name, entry] of Object.entries(modules)) {
        const active = selected.includes(name);
        const expected = active && args.includes("--force")
          ? read(path.join(import.meta.dirname, "../files/extensions", entry.template)) : "// custom " + name;
        assert.equal(read(path.join(cwd, entry.path)), expected);
        assert.equal(dependencies["@geexcode/geex-extensions-" + entry.template], active ? "11.0.0" : undefined);
        if (active) assert.ok(saved[name].syncedAt);
        else assert.deepEqual(saved[name], entry);
      }
    });
  }

  it("compares CLI entry paths via realpath", () => {
    assert.equal(isExecutedAsCli(process.argv[1], import.meta.url), true);
    assert.equal(isExecutedAsCli(process.argv[1], "file:///W:/not-the-same-entry.mjs"), false);
  });

  it("rejects unknown commands without spawning a process", () => {
    let spawned = false;
    const errors = [];
    const exitCode = runCli(["remove", "identity"], {
      output: { log() {}, error(message) { errors.push(message); } },
      spawn() {
        spawned = true;
        return { status: 0 };
      },
    });
    assert.equal(exitCode, 1);
    assert.equal(spawned, false);
    assert.deepEqual(errors, ["Unknown command: remove"]);
  });

  it("returns the child process exit code", () => {
    const calls = [];
    const exitCode = runCli(["add", "identity"], {
      collection: "collection.json",
      schematicsCli: "schematics.js",
      output: { log() {}, error() {} },
      spawn(executable, args, options) {
        calls.push({ executable, args, options });
        return { status: 7 };
      },
    });
    assert.equal(exitCode, 7);
    assert.equal(calls.length, 1);
    assert.equal(calls[0].args[1], "collection.json:add-module");
    assert.equal(calls[0].options.shell, false);
  });
});
