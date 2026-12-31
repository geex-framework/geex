import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { parseArgs } from "node:util";
import { loadSkills, skillPath } from "../bin/skill-source.mjs";

const read = file => fs.readFileSync(file, "utf8").replaceAll("\r\n", "\n");

function projectFiles(root) {
  const cli = "client/admin/ClientApp/node_modules/@geexcode/geex-module-schematics/bin/geex.mjs";
  const result = spawnSync(process.execPath, [cli, "skills", "check", "--json"], {
    cwd: root, encoding: "utf8", windowsHide: true,
  });
  if (result.error) throw result.error;
  if (result.status !== 0) throw new Error(result.stdout || result.stderr || "Project check failed");
  const receipt = JSON.parse(result.stdout);
  if (!receipt.ok) throw new Error("Project check failed");
  const source = receipt.checks.find(check => check.id === "skills.source");
  if (source) console.log("Project source:", source.message);
  const manifest = JSON.parse(read(path.join(root, ".geex/skills.json")));
  const names = Object.keys(manifest.files);
  if (!names.length || !names.every(skillPath)) throw new Error("Invalid project skill list");
  return new Map(names.map(name => [name, read(path.join(root, ".agents/skills", name))]));
}

function check(directory, expected) {
  const skills = new Set([...expected.keys()].map(file => file.split("/")[0]));
  const missing = new Set(expected.keys());
  const differences = [];
  for (const skill of skills) {
    const folder = path.join(directory, skill);
    if (!fs.existsSync(folder)) continue;
    for (const entry of fs.readdirSync(folder, { recursive: true, withFileTypes: true })) {
      if (entry.isDirectory()) continue;
      const file = path.join(entry.parentPath, entry.name);
      const name = path.relative(directory, file).replaceAll("\\", "/");
      if (!missing.delete(name)) differences.push("Extra: " + name);
      else if (!entry.isFile() || read(file) !== expected.get(name)) differences.push("Changed: " + name);
    }
  }
  for (const name of missing) differences.push("Missing: " + name);
  for (const difference of differences.sort()) console.error(difference);
  console.log(skills.size + " skills, " + expected.size + " files, differences: " + differences.length);
  if (differences.length) process.exitCode = 1;
}

try {
  const { values } = parseArgs({ options: { global: { type: "string" }, project: { type: "string" } } });
  if (values.global === "" || values.project === "") throw new Error("Expected a directory path");
  const home = process.env.CODEX_HOME || path.join(os.homedir(), ".codex");
  const directory = path.resolve(values.global ?? path.join(home, "skills"));
  const project = values.project && path.resolve(values.project);
  console.log("Source:", project || path.resolve(import.meta.dirname, "../files/skills"));
  console.log("Global:", directory);
  check(directory, project ? projectFiles(project) : loadSkills(path.resolve(import.meta.dirname, "../../..")).files);
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
