#!/usr/bin/env node
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const collection = path.resolve(__dirname, "../src/collection.json");
const require = createRequire(import.meta.url);

function resolveSchematicsCli() {
  return require.resolve("@angular-devkit/schematics-cli/bin/schematics.js");
}

export function isExecutedAsCli(entryPath = process.argv[1], metaUrl = import.meta.url) {
  if (!entryPath) {
    return false;
  }
  try {
    return fs.realpathSync.native(path.resolve(entryPath)) === fs.realpathSync.native(fileURLToPath(metaUrl));
  } catch {
    return path.resolve(entryPath) === fileURLToPath(metaUrl);
  }
}

export function buildInvocation(argv, resolvedCollection = collection, dependencies = {}) {
  const [command, ...rest] = argv;
  if (!command || command === "help" || command === "--help") {
    return {
      exitCode: command ? 0 : 1,
      message: `Usage:
  geex init [--dry-run] [--json]             Install workspace dependencies and restore the server
  geex dev [--dry-run] [--json]              Start server, wait for GraphQL, then start admin
  geex doctor [--json]                       Inspect SDKs, services and development certificates
  geex check [--schema <file|url>] [--write [--remove-obsolete]] [--json]
                                             Check modules and GraphQL, optionally regenerate clients
  geex test [--dry-run] [--json]             Run the isolated server and admin tests
  geex skills <init|sync|check> [--dry-run] [--json]
                                             Install, update or verify repository skills
  geex generate <contract.json> [--schema <file|url>] [--dry-run]
  geex add <name> [--template=<extension>] [--path=src/app/modules] [--force]
  geex sync [<name>|--all] [--path=src/app/modules] [--force]
`,
    };
  }

  const schematic = new Map([["add", "add-module"], ["sync", "sync-module"], ["generate", "generate"]]).get(command);
  if (!schematic) {
    return { exitCode: 1, error: `Unknown command: ${command}` };
  }

  if (command === "generate" && rest.some(arg => /^--(force|overwrite)(=|$)/.test(arg))) {
    return { exitCode: 1, error: "Business generation never overwrites custom code. Resolve the reported conflict first." };
  }
  const schematicArgs = rest
    .map(argument => {
      if (argument === "--force" || argument === "--force=true") {
        return "--overwrite";
      }
      if (argument === "--force=false") {
        return null;
      }
      return argument;
    })
    .filter(Boolean);

  if (command === "sync" && !schematicArgs.some(argument => !argument.startsWith("-"))) {
    if (!schematicArgs.includes("--all")) {
      schematicArgs.unshift("--all");
    }
  }

  return {
    executable: process.execPath,
    args: [
      dependencies.schematicsCli ?? resolveSchematicsCli(),
      `${resolvedCollection}:${schematic}`,
      ...schematicArgs,
    ],
  };
}

export function runCli(argv, dependencies = {}) {
  const invocation = buildInvocation(argv, dependencies.collection ?? collection, dependencies);
  const output = dependencies.output ?? console;
  if (invocation.message) {
    output.log(invocation.message);
    return invocation.exitCode;
  }
  if (invocation.error) {
    output.error(invocation.error);
    return invocation.exitCode;
  }

  const spawn = dependencies.spawn ?? spawnSync;
  const options = { stdio: "inherit", shell: false };
  if (argv[0] === "generate") {
    const cwd = dependencies.cwd ?? process.cwd();
    const root = path.resolve(cwd, "../../..");
    if (path.relative(root, cwd).split(path.sep).join("/") === "client/admin/ClientApp") options.cwd = root;
  }
  const result = spawn(invocation.executable, invocation.args, options);
  return result.status ?? 1;
}

if (isExecutedAsCli()) {
  const args = process.argv.slice(2);
  if (["init", "dev", "doctor", "check", "test", "skills"].includes(args[0])) {
    const { runProject } = await import("./project.mjs");
    process.exitCode = await runProject(args);
  } else {
    process.exitCode = runCli(args);
  }
}
