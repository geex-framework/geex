import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const packageRoot = fileURLToPath(new URL("../", import.meta.url));
const { name, version } = JSON.parse(fs.readFileSync(path.join(packageRoot, "package.json"), "utf8"));
const release = /^\d+\.\d+\.\d+(?:-[\w.-]+)?$/;
const submodule = "server/geex";
const sourcePath = "frontend_libs/geex-module-schematics/files/skills/";
const normalize = text => text.replaceAll("\r\n", "\n");

function git(cwd, ...args) {
  return execFileSync("git", args, { cwd, encoding: "utf8", windowsHide: true, stdio: ["ignore", "pipe", "pipe"] });
}

function pinnedSkills(root) {
  const checkout = path.join(root, submodule);
  if (!fs.existsSync(path.join(root, ".git"))) return;
  const index = git(root, "ls-files", "--stage", "--", submodule);
  if (!index.startsWith("160000 ")) return;
  const commit = /^160000 ([a-f0-9]+) 0\tserver\/geex\n?$/.exec(index)?.[1];
  if (!commit || !fs.existsSync(path.join(checkout, ".git")) || git(checkout, "rev-parse", "HEAD").trim() !== commit) {
    throw new Error("Check the pinned server/geex commit and run git submodule update --init -- server/geex");
  }
  // Only distribute the gitlink's blobs, even if this checkout contains local edits or extra files.
  const names = git(checkout, "ls-tree", "-rz", "--name-only", commit, "--", sourcePath)
    .split("\0").filter(Boolean).map(name => name.slice(sourcePath.length));
  if (!names.includes("catalog.json")) throw new Error("No Geex skills at server/geex " + commit);
  return {
    source: { submodule, commit },
    names,
    read: name => git(checkout, "cat-file", "blob", commit + ":" + sourcePath + name),
  };
}

export function validSource(source) {
  if (!source || Object.keys(source).length !== 2) return false;
  return (source.package === name && typeof source.version === "string" && release.test(source.version)) ||
    (source.submodule === submodule && typeof source.commit === "string" && /^(?:[a-f0-9]{40}|[a-f0-9]{64})$/.test(source.commit));
}

function bundledSkills(root) {
  const admin = path.join(root, "client/admin/ClientApp/package.json");
  const host = fs.existsSync(admin) ? JSON.parse(fs.readFileSync(admin, "utf8")) : {};
  const packages = { ...host.dependencies, ...host.devDependencies };
  for (const dependency of [name, "@geexcode/geex-angular"]) {
    const declared = packages[dependency];
    if (release.test(declared) && declared !== version) {
      throw new Error("Run " + name + "@" + declared + " to match " + dependency + " (running " + version + ")");
    }
  }
  const dir = path.join(packageRoot, "files/skills");
  const installed = path.join(path.dirname(admin), "node_modules", name);
  const workspace = packages[name]?.startsWith("workspace:") &&
    (fs.existsSync(path.join(packageRoot, "../pnpm-workspace.yaml")) ||
      (fs.existsSync(installed) && fs.realpathSync(installed) === fs.realpathSync(packageRoot)));
  return {
    source: { package: name, version },
    workspace,
    names: fs.readdirSync(dir, { recursive: true, withFileTypes: true })
      .filter(entry => entry.isFile())
      .map(entry => path.relative(dir, path.join(entry.parentPath, entry.name)).replaceAll("\\", "/")),
    read: file => fs.readFileSync(path.join(dir, file), "utf8"),
  };
}

export function skillPath(file) {
  return /^geex-[a-z0-9-]+\/(?:SKILL\.md|(?:references|scripts|assets|agents)\/(?:[\w-]+\/)*[\w-]+(?:\.[\w-]+)*)$/.test(file);
}

export function loadSkills(root) {
  const { source, names, read, workspace } = pinnedSkills(root) ?? bundledSkills(root);
  const catalog = JSON.parse(read("catalog.json"));
  const files = new Map();
  for (const name of names.sort()) {
    if (name === "catalog.json") continue;
    if (!skillPath(name) || !Object.hasOwn(catalog, name.split("/")[0])) {
      throw new Error("Unexpected skill file: " + name);
    }
    files.set(name, normalize(read(name)));
  }
  const rows = [];
  for (const [name, task] of Object.entries(catalog)) {
    const entry = name + "/SKILL.md";
    const body = files.get(entry);
    const header = /^---\n([\s\S]*?)\n---\n/.exec(body)?.[1];
    if (typeof task !== "string" || !task || !header?.split("\n").includes("name: " + name) ||
        !/^description: \S/m.test(header)) throw new Error("Invalid or missing " + entry);
    for (const [, link] of body.matchAll(/\]\(((?:references|scripts)\/[^)#]+)(?:#[^)]+)?\)/g)) {
      if (!files.has(name + "/" + link)) throw new Error("Missing " + link + " referenced by " + entry);
    }
    rows.push("| " + task + " | [" + name + "](.agents/skills/" + entry + ") |");
  }
  if (!rows.length) throw new Error("Empty Geex skills catalog");
  return { source, files, rows, workspace };
}
