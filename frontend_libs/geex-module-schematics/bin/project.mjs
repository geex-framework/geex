import { spawn, spawnSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { parseArgs } from "node:util";
import { configuration, checkGraphql, ready } from "./graphql.mjs";
import { checkLoggingMigration, obsoleteFiles } from "./migrations.mjs";
import { checkModules } from "./modules.mjs";

const exists = fs.existsSync;

function projectRoot(cwd, allowRepository = false) {
  for (let root = path.resolve(cwd); ; root = path.dirname(root)) {
    if (allowRepository && exists(path.join(root, ".git"))) return root;
    if (exists(path.join(root, "client/admin/ClientApp/package.json")) && exists(path.join(root, "server"))) return root;
    if (root === path.dirname(root)) throw new Error(allowRepository
      ? "Run geex skills in a Git repository or an extracted Geex project"
      : "Run from a Geex project containing server and client/admin/ClientApp");
  }
}

export function project(cwd) {
  const root = projectRoot(cwd);
  const admin = path.join(root, "client/admin/ClientApp");
  const json = path.join(admin, "package.json");
  const server = path.join(root, "server");
  const names = fs.readdirSync(server).filter(name =>
    name.endsWith(".Server") && exists(path.join(server, name, name + ".csproj")));
  if (names.length !== 1) throw new Error("Expected one host at server/<name>.Server/<name>.Server.csproj");
  const name = names[0];
  const tests = name.replace(/\.Server$/, ".Tests");
  return {
    root, admin, manifest: JSON.parse(fs.readFileSync(json, "utf8")),
    api: path.join("server", name, name + ".csproj"),
    tests: path.join("server", tests, tests + ".csproj"),
  };
}

function pnpm(args) {
  if (process.platform !== "win32") return ["pnpm", ...args];
  // pnpm.cmd cannot be executed directly by spawn on Windows. All arguments are fixed below.
  if (process.env.npm_execpath && /pnpm\.c?js$/i.test(process.env.npm_execpath)) {
    return [process.execPath, process.env.npm_execpath, ...args];
  }
  const command = args.map(arg => /^[\w.-]+$/.test(arg) ? arg : "'" + arg.replaceAll("'", "''") + "'").join(" ");
  return ["pwsh", "-NoProfile", "-Command", "pnpm " + command + "; exit $LASTEXITCODE"];
}

function probe([exe, ...args]) {
  const result = spawnSync(exe, args, { encoding: "utf8", timeout: 10000, windowsHide: true });
  return result.status === 0 ? result.stdout.trim() : "";
}

async function doctor(host, record) {
  const [major, minor] = process.versions.node.split(".").map(Number);
  record("node", (major === 20 && minor >= 19) || (major === 22 && minor >= 12) || major === 24,
    process.version + " (Angular 20 requires 20.19+, 22.12+ or 24.x)");
  for (const [id, command, minimum] of [
    ["dotnet", ["dotnet", "--version"], 10],
    ["pnpm", pnpm(["--version"]), 10],
    ["pwsh", ["pwsh", "-NoProfile", "-Command", "$PSVersionTable.PSVersion.ToString()"], 7],
    ["compose", ["docker", "compose", "version", "--short"], 2],
  ]) {
    const value = probe(command);
    const ok = Number.parseInt(value.replace(/^v/, ""), 10) >= minimum;
    record(id, ok, ok ? value : "Install " + id + " " + minimum + "+ and check PATH");
  }
  const docker = probe(["docker", "info", "--format", "{{.ServerVersion}}"]);
  record("docker", !!docker, docker || "Start Docker and check the active context");
  const certs = [...(host.manifest.scripts?.start ?? "").matchAll(/--ssl-(?:cert|key)[=\s]+([^\s]+)/g)];
  for (const [, relative] of certs) {
    record("certificate." + path.extname(relative).slice(1), exists(path.resolve(host.admin, relative)),
      relative + " (dev_env/certs)");
  }
  const compose = path.join(host.root, "docker-compose.yml");
  if (docker && exists(compose)) {
    const services = probe(["docker", "compose", "-f", compose, "ps", "--services", "--status", "running"]);
    record("compose.running", !!services, services ? services.split(/\s+/).join(", ") : "No running services. Check docker compose ps");
  }
  const { endpoint } = await configuration(host.admin);
  const live = await ready(endpoint);
  record("graphql.endpoint", live, live ? "Ready" : "Check API, TLS and .graphqlrc.yml");
}

function runStep(label, command, cwd, { json, dry }, record) {
  const [exe, ...args] = command;
  const display = command.join(" ");
  if (dry) {
    record(label, true, display);
    return true;
  }
  const child = spawnSync(exe, args, { cwd, stdio: json ? ["ignore", 2, 2] : "inherit", windowsHide: true });
  record(label, child.status === 0, display + " (exit " + (child.status ?? child.error?.code ?? child.signal) + ")");
  return child.status === 0;
}

async function dev(host, options, record) {
  const commands = [["dotnet", "run", "--project", host.api], pnpm(["run", "start"])];
  if (options.dry) {
    record("server", true, commands[0].join(" "));
    record("admin", true, commands[1].join(" ") + " after GraphQL is ready");
    return;
  }
  const { endpoint } = await configuration(host.admin);
  if (!endpoint) throw new Error("Expected a server URL in .graphqlrc.yml");
  if (await ready(endpoint)) throw new Error("GraphQL already running. Stop the existing host before starting geex dev");
  const running = new Set();
  let stopped = false;
  function start([exe, ...args], cwd) {
    const child = spawn(exe, args, {
      cwd, stdio: options.json ? ["ignore", 2, 2] : "inherit", detached: process.platform !== "win32",
    });
    running.add(child);
    return new Promise(resolve => {
      child.once("error", () => { running.delete(child); resolve(1); });
      child.once("exit", code => { running.delete(child); resolve(code ?? 1); });
    });
  }
  function stop() {
    stopped = true;
    for (const child of running) {
      if (!child.pid) continue;
      if (process.platform === "win32") spawnSync("taskkill", ["/pid", String(child.pid), "/T", "/F"], { stdio: "ignore" });
      else {
        try { process.kill(-child.pid, "SIGTERM"); } catch (error) { if (error.code !== "ESRCH") throw error; }
      }
    }
  }
  process.once("SIGINT", stop);
  process.once("SIGTERM", stop);
  try {
    const server = start(commands[0], host.root);
    const deadline = Date.now() + 120000;
    while (!stopped && running.size && Date.now() < deadline) {
      if (await ready(endpoint)) {
        if (stopped || !running.size) break;
        record("server", true, "GraphQL ready");
        const exit = await Promise.race([server, start(commands[1], host.admin)]);
        record("dev", stopped || exit === 0, "Service exit " + exit);
        return;
      }
      await Promise.race([server, delay(750)]);
    }
    if (!stopped) record("server", false, "API exited or was not ready in 120s. Run geex doctor");
  } finally {
    process.off("SIGINT", stop);
    process.off("SIGTERM", stop);
    stop();
  }
}

function runSteps(host, command, options, record) {
  const { root, admin, api, tests, manifest } = host;
  const step = (id, args, cwd = root) => runStep(id, args, cwd, options, record);
  if (command === "init") {
    const lockMode = exists(path.join(root, "pnpm-lock.yaml")) ? "--frozen-lockfile" : "--no-frozen-lockfile";
    if (!step("install", pnpm(["install", lockMode]))) return;
    if (manifest.dependencies?.["@geexcode/geex-angular"]?.startsWith("workspace:") &&
        !step("workspace.build", pnpm(["--filter", "{./client/admin/ClientApp}^...", "--fail-if-no-match", "run", "build"]))) return;
    step("restore", ["dotnet", "restore", api]);
    return;
  }
  if (!exists(path.join(root, tests))) throw new Error("Missing test project " + tests);
  if (!options.dry && !process.env.GeexCoreModuleOptions__ConnectionString?.trim()) {
    throw new Error("The test host deletes collections. Set GeexCoreModuleOptions__ConnectionString to an isolated test database");
  }
  if (!step("server.tests", ["dotnet", "test", tests])) return;
  if (!step("admin.build", pnpm(["run", "build"]), admin)) return;
  const adminTests = manifest.scripts?.["test:node"] ? ["run", "test:node"] : ["exec", "ng", "test", "--watch=false"];
  step("admin.tests", pnpm(adminTests), admin);
}

export async function runProject([command, ...args]) {
  const json = args.includes("--json");
  const checks = [];
  function record(id, ok, message, level) {
    checks.push({ id, ok, message, ...(level && { level }) });
    if (!json) console.log((level === "warning" ? "[WARN] " : ok ? "[OK] " : "[ERROR] ") + id + "  " + message);
  }
  let invalid = false;
  let dry = false;
  try {
    const options = { json: { type: "boolean" } };
    if (command === "check") Object.assign(options, { schema: { type: "string" }, write: { type: "boolean" }, "remove-obsolete": { type: "boolean" } });
    if (["init", "dev", "test", "skills"].includes(command)) options["dry-run"] = { type: "boolean" };
    const { values, positionals } = parseArgs({ args, options, allowPositionals: command === "skills" });
    dry = !!values["dry-run"];
    if (command === "skills") {
      const { runSkills } = await import("./skills.mjs");
      if (positionals.length !== 1 || !["init", "sync", "check"].includes(positionals[0])) {
        invalid = true;
        record("usage", false, "Expected geex skills <init|sync|check> [--dry-run] [--json]");
      } else {
        runSkills(projectRoot(process.cwd(), true), positionals[0], dry, record);
      }
    } else {
      const host = project(process.cwd());
      if (command === "check") {
        if (values["remove-obsolete"] && !values.write) {
          invalid = true;
          record("usage", false, "--remove-obsolete requires geex check --write");
        } else {
          checkModules(host, record);
          checkLoggingMigration(host, record);
          const obsolete = obsoleteFiles(host.admin);
          const remove = values["remove-obsolete"] && checks.every(c => c.ok) && obsolete.every(x => !x.reason);
          if (obsolete.length && !remove) {
            for (const item of obsolete) {
              const action = item.reason || "unused original, eligible for --write --remove-obsolete";
              record("migration.obsolete", false, item.relative + " (" + action + "). " + item.hint);
            }
          } else if (!values.write || checks.every(c => c.ok)) {
            await checkGraphql(host.admin, values.schema, !!values.write, record, obsolete);
          }
        }
      } else if (command === "doctor") await doctor(host, record);
      else if (command === "dev") await dev(host, { json, dry }, record);
      else runSteps(host, command, { json, dry }, record);
    }
  } catch (error) {
    invalid = error.code?.startsWith("ERR_PARSE_ARGS") ?? false;
    const details = error.errors?.map(e => e.message).join("\n") || error.message;
    const message = /@graphql-codegen\/cli/.test(details) && error.code === "MODULE_NOT_FOUND"
      ? "Missing @graphql-codegen/cli. Run geex init"
      : details.replace(/https?:\/\/\S+/g, "[endpoint]");
    record(invalid ? "usage" : command, false, message);
  }
  const ok = checks.every(c => c.ok);
  if (json) console.log(JSON.stringify({ command, ok, dryRun: dry, checks }));
  return invalid ? 2 : ok ? 0 : 1;
}
