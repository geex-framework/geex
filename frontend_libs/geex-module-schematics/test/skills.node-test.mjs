import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { runSkills } from "../bin/skills.mjs";

const cli = path.resolve(import.meta.dirname, "../bin/geex.mjs");
const bundle = path.resolve(import.meta.dirname, "../files/skills");
const skills = ["geex-admin-pages", "geex-authorization", "geex-backend", "geex-data-access", "geex-graphql", "geex-testing"];
const state = ".geex/skills.json";
const example = ".agents/skills/geex-admin-pages/SKILL.md";
const git = (cwd, ...args) => execFileSync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.test",
  "-c", "core.autocrlf=false", "-c", "commit.gpgSign=false", ...args], { cwd, encoding: "utf8", stdio: "pipe" }).trim();
const sha256 = text => createHash("sha256").update(text.replaceAll("\r\n", "\n")).digest("hex");

function fixture(t) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "geex skills "));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  function save(file, text) {
    fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
    fs.writeFileSync(path.join(root, file), text);
  }
  save("client/admin/ClientApp/package.json", "{}");
  save("server/Demo.Server/Demo.Server.csproj", "<Project/>");
  const read = file => fs.readFileSync(path.join(root, file), "utf8");
  const exists = file => fs.existsSync(path.join(root, file));
  const run = (action, dry = false) => {
    const failures = [];
    runSkills(root, action, dry, (id, ok, message) => { if (!ok) failures.push([id, message]); });
    return failures;
  };
  return { root, save, read, exists, run };
}

test("skills CLI finds the project from the admin directory, previews, installs and checks without a live API", t => {
  const { root, exists, read, save } = fixture(t);
  function invoke(code, ...args) {
    const result = spawnSync(process.execPath, [cli, "skills", ...args, "--json"], {
      cwd: path.join(root, "client/admin/ClientApp"), encoding: "utf8",
    });
    assert.equal(result.status, code, result.stdout + result.stderr);
    const receipt = JSON.parse(result.stdout);
    assert.equal(receipt.ok, code === 0);
    return receipt;
  }
  invoke(2, "bad");
  invoke(2, "sync", "--force");
  invoke(2, "init", "sync");
  invoke(1, "check");
  invoke(1, "sync");
  assert.equal(invoke(0, "init", "--dry-run").dryRun, true);
  for (const file of [".agents", ".geex", "AGENTS.md"]) assert.equal(exists(file), false);
  invoke(0, "init");
  const original = read(state);
  assert.equal(invoke(0, "init").checks.some(c => c.id === "skills.file"), false);
  invoke(0, "check");
  assert.equal(read(state), original);
  assert.equal(exists("client/admin/ClientApp/.agents"), false);
  save(example, "local");
  assert.ok(invoke(1, "check").checks.some(entry => entry.message.includes(example)));
  assert.equal(read(example), "local");
  assert.equal(read(state), original);
});

test("the manifest, guidance and complete repository skills refer to the same published files", t => {
  const { root, run, read, exists } = fixture(t);
  assert.deepEqual(run("init"), []);
  assert.deepEqual(fs.readdirSync(path.join(root, ".agents/skills")).sort(), skills);
  const data = JSON.parse(read(state));
  const pkg = JSON.parse(fs.readFileSync(path.resolve(bundle, "../../package.json"), "utf8"));
  assert.deepEqual(data.source, { package: pkg.name, version: pkg.version });
  for (const name of skills) {
    const base = ".agents/skills/" + name + "/";
    assert.ok(read("AGENTS.md").includes("](" + base + "SKILL.md)"));
    const entry = read(base + "SKILL.md");
    assert.ok(entry.startsWith("---\nname: " + name + "\ndescription: "));
    for (const [, link] of entry.matchAll(/\]\(((?:references|scripts)\/[^)#]+)(?:#[^)]+)?\)/g)) {
      assert.ok(exists(base + link), name + "/" + link);
    }
    for (const relative of fs.readdirSync(path.join(bundle, name), { recursive: true })) {
      const file = path.join(bundle, name, relative);
      if (!fs.statSync(file).isFile()) continue;
      const suffix = relative.replaceAll("\\", "/");
      assert.equal(read(base + suffix), fs.readFileSync(file, "utf8").replaceAll("\r\n", "\n"));
      assert.equal(data.files[name + "/" + suffix], sha256(read(base + suffix)));
    }
  }
  assert.ok(exists(".agents/skills/geex-graphql/scripts/check-operations.cjs"));
  const pages = read(".agents/skills/geex-admin-pages/references/page-patterns.md");
  for (const api of ["reviewedOperation", "batchOperation", "targets", "revision"]) {
    assert.ok(pages.includes(api), `Missing batch operation guidance for ${api}`);
  }
  assert.ok(exists(".agents/skills/geex-testing/scripts/Test-Trx.ps1"));
});

test("init adopts matching files and preserves project instructions, CRLF, local skills and module configuration", t => {
  const { run, read, save } = fixture(t);
  const prefix = "\uFEFF# Local project\r\n\r\nKeep this.";
  const custom = ".agents/skills/teams/SKILL.md";
  const modules = "client/admin/ClientApp/.geex/modules.json";
  save("AGENTS.md", prefix);
  save(custom, "custom");
  save(modules, "local modules");
  save(example, fs.readFileSync(path.join(bundle, "geex-admin-pages/SKILL.md"), "utf8").replace(/\r?\n/g, "\r\n"));
  assert.deepEqual(run("init"), []);
  assert.ok(read("AGENTS.md").startsWith(prefix + "\r\n\r\n<!-- geex:skills -->"));
  assert.ok(!read("AGENTS.md").match(/(?<!\r)\n/));
  save("AGENTS.md", read("AGENTS.md") + "Extra instructions.\r\n");
  assert.deepEqual(run("check"), []);
  assert.deepEqual(run("sync"), []);
  assert.equal(read(custom), "custom");
  assert.equal(read(modules), "local modules");
  assert.ok(read(example).includes("\r\n"));
  assert.ok(read("AGENTS.md").endsWith("Extra instructions.\r\n"));
});

test("init preflights unmanaged collisions before creating the manifest or other files", t => {
  const { exists, run, read, save } = fixture(t);
  const custom = ".agents/skills/geex-testing/scripts/Test-Trx.ps1";
  save(custom, "mine");
  assert.ok(run("init").some(([, message]) => message.includes(custom)));
  assert.equal(read(custom), "mine");
  for (const file of ["AGENTS.md", example, state]) assert.equal(exists(file), false);
});

test("a locally deleted file and modified routing block prevent the entire sync", t => {
  const { root, run, read, save } = fixture(t);
  assert.deepEqual(run("init"), []);
  const original = read(state);
  const custom = read("AGENTS.md").replace("## Geex", "## Custom");
  save("AGENTS.md", custom);
  fs.unlinkSync(path.join(root, example));
  const conflicts = run("sync").filter(([id]) => id === "skills.conflict");
  assert.equal(conflicts.length, 2);
  assert.equal(read("AGENTS.md"), custom);
  assert.equal(read(state), original);
});

test("invalid routing markers, unsafe manifest paths and linked directories never cause unrelated writes", t => {
  const { root, run, read, save, exists } = fixture(t);
  save("AGENTS.md", "<!-- geex:skills -->");
  assert.throws(() => run("init"), /markers/);
  assert.equal(exists(example), false);
  save("AGENTS.md", "local");
  assert.deepEqual(run("init"), []);
  const data = JSON.parse(read(state));
  save(".agents/local", "keep");
  data.files["../local"] = sha256("keep");
  save(state, JSON.stringify(data));
  assert.throws(() => run("sync"), /Invalid/);
  assert.equal(read(".agents/local"), "keep");
  const other = fixture(t);
  fs.symlinkSync(path.join(root, ".agents"), path.join(other.root, ".agents"), "junction");
  assert.throws(() => other.run("init"), /ordinary/);
  assert.equal(other.exists(state), false);
});

test("a Git submodule supplies only pinned blobs and upgrades all managed files after conflicts are resolved", t => {
  const { root, run, read, save, exists } = fixture(t);
  const source = path.join(root, "server/geex");
  const relative = "server/geex/frontend_libs/geex-module-schematics/files/skills";
  const local = "geex-backend/SKILL.md";
  const oldName = ".agents/skills/geex-backend/references/old.md";
  const newName = ".agents/skills/geex-backend/references/new.md";
  const content = "---\nname: geex-backend\ndescription: Example\n---\n";
  git(root, "init", "--quiet");
  fs.mkdirSync(source);
  git(source, "init", "--quiet");
  function commit() {
    git(source, "add", ".");
    git(source, "commit", "-qm", "skills");
    return git(source, "rev-parse", "HEAD");
  }
  function pin(id) {
    git(root, "update-index", "--add", "--cacheinfo", "160000," + id + ",server/geex");
  }
  save(relative + "/catalog.json", '{"geex-backend":"Old task"}');
  save(relative + "/" + local, content + "one");
  save(relative + "/geex-backend/references/old.md", "old");
  const first = commit();
  pin(first);
  save(relative + "/" + local, "uncommitted");
  save(relative + "/geex-backend/references/tmp.md", "not versioned");
  assert.deepEqual(run("init"), []);
  assert.equal(read(".agents/skills/" + local), content + "one");
  assert.equal(exists(".agents/skills/geex-backend/references/tmp.md"), false);
  assert.deepEqual(JSON.parse(read(state)).source, { submodule: "server/geex", commit: first });
  const original = read(state);
  git(source, "rm", "-q", "frontend_libs/geex-module-schematics/files/skills/geex-backend/references/old.md");
  fs.unlinkSync(path.join(root, relative, "geex-backend/references/tmp.md"));
  save(relative + "/catalog.json", '{"geex-backend":"New task"}');
  save(relative + "/" + local, content + "two");
  save(relative + "/geex-backend/references/new.md", "new");
  const second = commit();
  assert.throws(() => run("sync"), /pinned/);
  pin(second);
  assert.ok(run("check").length);
  assert.ok(run("init").length);
  assert.deepEqual(run("sync", true), []);
  assert.equal(read(state), original);
  assert.equal(exists(newName), false);
  save("AGENTS.md", "# Before\n" + read("AGENTS.md") + "\n# After");
  save(oldName, "my notes");
  assert.ok(run("sync").some(([, message]) => message.includes(oldName)));
  assert.equal(exists(newName), false);
  assert.equal(read(".agents/skills/" + local), content + "one");
  assert.equal(read(state), original);
  assert.equal(read(oldName), "my notes");
  save(oldName, "old");
  assert.deepEqual(run("sync"), []);
  assert.equal(read(".agents/skills/" + local), content + "two");
  assert.equal(read(newName), "new");
  assert.equal(exists(oldName), false);
  assert.equal(JSON.parse(read(state)).source.commit, second);
  assert.match(read("AGENTS.md"), /^# Before\n[\s\S]*New task[\s\S]*# After$/);
  assert.deepEqual(run("check"), []);
});

test("a release change updates the source pin on sync and check only reports the proposed update", t => {
  const { run, read, save } = fixture(t);
  assert.deepEqual(run("init"), []);
  const installed = read(state);
  const previous = JSON.parse(installed);
  previous.source.version = "1.2.3";
  save(state, JSON.stringify(previous));
  assert.ok(run("check").length);
  assert.equal(JSON.parse(read(state)).source.version, "1.2.3");
  assert.deepEqual(run("sync"), []);
  assert.equal(read(state), installed);
});

test("workspace checks compare the files against the template without replacing its release pin", t => {
  const { run, read, save } = fixture(t);
  save("client/admin/ClientApp/package.json", JSON.stringify({
    dependencies: { "@geexcode/geex-module-schematics": "workspace:*" },
  }));
  assert.deepEqual(run("init"), []);
  const published = JSON.parse(read(state));
  published.source.version = "11.0.0";
  save(state, JSON.stringify(published));
  assert.deepEqual(run("check"), []);
  assert.deepEqual(run("sync"), []);
  assert.equal(JSON.parse(read(state)).source.version, "11.0.0");
  save(example, "custom");
  assert.ok(run("check").length);
});

test("a missing or incomplete submodule never falls back to unrelated bundled skills", t => {
  const { root, run, save, exists } = fixture(t);
  git(root, "init", "--quiet");
  save(".gitmodules", '[submodule "geex"]\n  path = server/geex\n');
  git(root, "update-index", "--add", "--cacheinfo", "160000," + "a".repeat(40) + ",server/geex");
  assert.throws(() => run("init"), /git submodule update/);
  const repo = path.join(root, "server/geex");
  fs.mkdirSync(repo);
  git(repo, "init", "--quiet");
  git(repo, "commit", "--allow-empty", "-qm", "old version");
  git(root, "update-index", "--add", "--cacheinfo", "160000," + git(repo, "rev-parse", "HEAD") + ",server/geex");
  assert.throws(() => run("init"), /No Geex skills/);
  assert.equal(exists(state), false);
  assert.equal(exists(example), false);
});

test("a workspace must not accept an incomplete source pin as a matching release", t => {
  const { run, read, save } = fixture(t);
  save("client/admin/ClientApp/package.json", JSON.stringify({
    devDependencies: { "@geexcode/geex-module-schematics": "workspace:*" },
  }));
  assert.deepEqual(run("init"), []);
  const data = JSON.parse(read(state));
  for (const source of [{ package: data.source.package }, { submodule: "server/geex", commit: "unknown" }]) {
    const broken = JSON.stringify({ ...data, source });
    save(state, broken);
    assert.throws(() => run("check"), /Invalid .geex\/skills.json/);
    assert.throws(() => run("sync"), /Invalid .geex\/skills.json/);
    assert.equal(read(state), broken);
  }
});

test("the gitlink alone prevents falling back to packaged skills without a checkout", t => {
  const { root, run, exists } = fixture(t);
  git(root, "init", "--quiet");
  git(root, "update-index", "--add", "--cacheinfo", "160000," + "b".repeat(40) + ",server/geex");
  assert.throws(() => run("init"), /git submodule update/);
  assert.equal(exists(state), false);
});

if (process.env.GEEX_TEMPLATE_ROOT) {
  test("the solution template pins the skill source to the CLI version used in downloads", () => {
    const root = path.resolve(process.env.GEEX_TEMPLATE_ROOT);
    const admin = JSON.parse(fs.readFileSync(path.join(root, "client/admin/ClientApp/package.json"), "utf8"));
    const manifest = JSON.parse(fs.readFileSync(path.join(root, state), "utf8"));
    assert.deepEqual(manifest.source, { package: "@geexcode/geex-module-schematics", version: admin.config.geexVersion });
  });

  test("the official solution template ships the same skills and routing as the framework", () => {
    const errors = [];
    runSkills(path.resolve(process.env.GEEX_TEMPLATE_ROOT), "check", false, (id, ok, message) => {
      if (!ok) errors.push(message);
    });
    assert.deepEqual(errors, []);
  });

  test("the installed template CLI recognizes injected workspace packages", () => {
    const cwd = path.resolve(process.env.GEEX_TEMPLATE_ROOT, "client/admin/ClientApp");
    const installed = path.join(cwd, "node_modules/@geexcode/geex-module-schematics/bin/geex.mjs");
    const result = spawnSync(process.execPath, [installed, "skills", "check", "--json"], { cwd, encoding: "utf8" });
    assert.equal(result.status, 0, result.stdout + result.stderr);
    assert.equal(JSON.parse(result.stdout).ok, true);
  });
}

function checkGlobal(directory, ...args) {
  const script = path.resolve(import.meta.dirname, "../scripts/check-global-skills.mjs");
  return spawnSync(process.execPath, [script, "--global", directory, ...args], { encoding: "utf8" });
}

test("the global check compares all managed files, ignores unrelated skills and never repairs drift", t => {
  const { root, run, save, read, exists } = fixture(t);
  assert.deepEqual(run("init"), []);
  const global = path.join(root, ".agents/skills");
  const reference = ".agents/skills/geex-graphql/references/operations.md";
  const script = ".agents/skills/geex-testing/scripts/Test-Trx.ps1";
  const extra = ".agents/skills/geex-backend/references/retired.md";
  save(reference, read(reference).replaceAll("\n", "\r\n"));
  save(".agents/skills/geex-login/SKILL.md", "personal");
  const matching = checkGlobal(global);
  assert.equal(matching.status, 0, matching.stderr);
  assert.match(matching.stdout, /6 skills/);

  save(example, "local");
  save(reference, "custom");
  fs.unlinkSync(path.join(root, script));
  save(extra, "keep");
  const changed = checkGlobal(global);
  assert.equal(changed.status, 1);
  for (const file of [example, reference, script, extra]) {
    assert.ok(changed.stderr.includes(file.slice(".agents/skills/".length)), changed.stderr);
  }
  assert.equal(read(example), "local");
  assert.equal(read(reference), "custom");
  assert.equal(exists(script), false);
  assert.equal(read(extra), "keep");
  assert.equal(read(".agents/skills/geex-login/SKILL.md"), "personal");
  assert.equal(checkGlobal(path.join(root, "absent")).status, 1);
  assert.equal(exists("absent"), false);
});

test("the global check verifies the chosen project's routing before trusting its manifest", t => {
  const { root, run, save, read } = fixture(t);
  assert.deepEqual(run("init"), []);
  const global = path.join(root, ".agents/skills");
  assert.equal(checkGlobal(global, "--project", root).status, 1);
  const modules = path.join(root, "client/admin/ClientApp/node_modules/@geexcode");
  fs.mkdirSync(modules, { recursive: true });
  fs.symlinkSync(path.resolve(bundle, "../.."), path.join(modules, "geex-module-schematics"), "junction");
  const matching = checkGlobal(global, "--project", root);
  assert.equal(matching.status, 0, matching.stderr);
  assert.match(matching.stdout, /@geexcode\/geex-module-schematics@/);
  save("AGENTS.md", read("AGENTS.md").replace("## Geex", "## Local"));
  const invalid = checkGlobal(global, "--project", root);
  assert.equal(invalid.status, 1);
  assert.match(invalid.stderr, /AGENTS\.md/);
  assert.match(read("AGENTS.md"), /## Local/);
});

test("a mismatched pinned CLI package does not silently change a project", t => {
  const { run, save, exists } = fixture(t);
  save("client/admin/ClientApp/package.json", JSON.stringify({
    devDependencies: { "@geexcode/geex-module-schematics": "99.9.9" },
  }));
  assert.throws(() => run("init"), /99\.9\.9/);
  assert.equal(exists(state), false);
});
