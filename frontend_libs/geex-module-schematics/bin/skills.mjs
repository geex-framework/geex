import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { isDeepStrictEqual } from "node:util";
import { loadSkills, skillPath, validSource } from "./skill-source.mjs";

const manifest = ".geex/skills.json";
const start = "<!-- geex:skills -->";
const end = "<!-- /geex:skills -->";
const hash = text => createHash("sha256").update(text.replaceAll("\r\n", "\n")).digest("hex");

function read(root, relative) {
  let file = root;
  const parts = relative.split("/");
  for (const [index, part] of parts.entries()) {
    file = path.join(file, part);
    const stat = fs.lstatSync(file, { throwIfNoEntry: false });
    if (!stat) return;
    if (index === parts.length - 1 ? !stat.isFile() || stat.nlink > 1 : !stat.isDirectory()) {
      throw new Error("Expected an ordinary project path: " + relative);
    }
  }
  return fs.readFileSync(file, "utf8");
}

function previousState(root) {
  const text = read(root, manifest);
  if (text === undefined) return;
  const data = JSON.parse(text);
  const digest = value => typeof value === "string" && /^[0-9a-f]{64}$/.test(value);
  if (data?.schemaVersion !== 1 || !validSource(data.source) || !digest(data.instructions) ||
      !data.files || Array.isArray(data.files) ||
      !Object.keys(data.files).length || Object.entries(data.files).some(([file, sha]) => !skillPath(file) || !digest(sha))) {
    throw new Error("Invalid " + manifest + ". Restore the project manifest before syncing.");
  }
  return data;
}

function guidance(rows) {
  return [
    start, "## Geex 框架开发", "",
    "当任务涉及下表中的能力时, Agent 应按任务选用本仓对应的所有技能.", "",
    "| 任务 | 技能 |", "| --- | --- |", ...rows, "",
    "当技能示例与宿主实际版本有差异时, Agent 应依据宿主锁定的依赖和公开契约核对用法.",
    end,
  ].join("\n");
}

function instructions(root, block) {
  const text = read(root, "AGENTS.md") ?? "";
  const first = text.indexOf(start);
  const last = text.indexOf(end);
  const newline = text.includes("\r\n") ? "\r\n" : "\n";
  const rendered = block.replaceAll("\n", newline);
  if (first === -1 && last === -1) {
    const separator = !text ? "" : text.endsWith("\n") ? newline : newline + newline;
    return { content: text + separator + rendered + newline };
  }
  if (first < 0 || last < first || text.lastIndexOf(start) !== first || text.lastIndexOf(end) !== last) {
    throw new Error("Check the geex:skills markers in AGENTS.md");
  }
  const after = last + end.length;
  return { current: text.slice(first, after), content: text.slice(0, first) + rendered + text.slice(after) };
}

export function runSkills(root, action, dry, record) {
  const previous = previousState(root);
  if (!previous && action !== "init") throw new Error("Missing " + manifest + ". Run geex skills init");
  const { source, files, rows, workspace } = loadSkills(root);
  const block = guidance(rows);
  const next = {
    schemaVersion: 1, source, instructions: hash(block),
    files: Object.fromEntries([...files].map(([name, content]) => [name, hash(content)])),
  };
  const changes = [];
  const conflicts = [];
  function plan(file, current, expected, baseline, content) {
    const actual = current === undefined ? undefined : hash(current);
    if (actual === expected) return;
    if (actual !== baseline) conflicts.push(file);
    else changes.push({ file, content });
  }

  const agents = instructions(root, block);
  plan("AGENTS.md", agents.current, next.instructions, previous?.instructions, agents.content);
  for (const name of new Set([...files.keys(), ...Object.keys(previous?.files ?? {})])) {
    const file = ".agents/skills/" + name;
    plan(file, read(root, file), next.files[name], previous?.files[name], files.get(name));
  }
  // The workspace CLI has a placeholder version until release.ps1 prepares the package.
  // Keep the template's release pin while its complete payload matches this workspace.
  if (workspace && previous?.source?.package === source.package &&
      previous.instructions === next.instructions && isDeepStrictEqual(previous.files, next.files)) {
    next.source = previous.source;
  }
  if (!isDeepStrictEqual(previous, next)) {
    changes.push({ file: manifest, content: JSON.stringify(next, null, 2) + "\n" });
  }

  record("skills.source", true, source.commit ? source.submodule + "@" + source.commit
    : source.package + "@" + next.source.version + (workspace ? " (workspace)" : ""));
  if (conflicts.length) {
    for (const file of conflicts) record("skills.conflict", false, "Local change: " + file);
    record("skills", false, "No files changed. Resolve local changes and retry.");
    return;
  }
  const blocked = action === "check" || (action === "init" && !!previous);
  if (changes.length && blocked) {
    record("skills", false, "Run geex skills sync: " + changes.map(change => change.file).join(", "));
    return;
  }
  for (const { file, content } of changes) {
    if (!dry) {
      const target = path.join(root, file);
      if (content === undefined) fs.unlinkSync(target);
      else {
        fs.mkdirSync(path.dirname(target), { recursive: true });
        fs.writeFileSync(target, content);
      }
    }
    record("skills.file", true, (content === undefined ? "Remove " : "Write ") + file);
  }
  const count = changes.length + (dry ? " planned" : "") + (changes.length === 1 ? " change" : " changes");
  record("skills", true, rows.length + " skills, " + count);
}
