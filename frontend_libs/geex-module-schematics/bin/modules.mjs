import { checkBusiness } from "./business.mjs";
import fs from "node:fs";
import path from "node:path";
import { registeredSource } from "../src/add-module/index.js";
import { checkHostNames } from "../src/host-names.js";
import { isInstalledTemplate, moduleDefinition } from "../src/template-utils.js";
import { missingDependencies } from "../src/extension-dependencies.js";

function registration(admin, source, name, targetPath, definition = moduleDefinition(name)) {
  try {
    checkHostNames(file => {
      const absolute = path.join(admin, file);
      return fs.existsSync(absolute) && fs.readFileSync(absolute, "utf8");
    }, "src/app/modules", definition);
    if (registeredSource(source, { name, targetPath, definition }) !== source) {
      return "Incomplete registration in module-registry.ts. Check installedModules, routes, menus and i18n";
    }
  } catch (error) {
    return error.message;
  }
}

export function checkModules({ admin, manifest, root = path.resolve(admin, "../../..") }, record) {
  const missingRegistration = registration.bind(null, admin);
  const packages = { ...manifest.peerDependencies, ...manifest.optionalDependencies, ...manifest.dependencies, ...manifest.devDependencies };
  const entries = Object.entries(packages).filter(([name]) => name.startsWith("@geexcode/"));
  if (!entries.length) record("packages", false, "No Geex packages in client/admin/ClientApp/package.json");
  const reference = packages["@geexcode/geex-angular"];
  for (const [name, version] of entries) {
    const file = path.join(admin, "node_modules", name, "package.json");
    const installed = fs.existsSync(file) && JSON.parse(fs.readFileSync(file, "utf8")).version;
    const pinned = /^\d+\.\d+\.\d+/.test(version);
    const ok = !!installed && (!pinned || (installed === version && version === reference));
    record("package." + name, ok, ok ? installed : "Check " + name + " (" + version + ") against geex-angular and run geex init");
  }

  const config = path.join(admin, ".geex/modules.json");
  const file = path.join(admin, "src/app/modules/module-registry.ts");
  const business = path.join(root, ".geex/business");
  if (fs.existsSync(business)) {
    const source = fs.existsSync(file) ? fs.readFileSync(file, "utf8") : "";
    checkBusiness(root, business, source, missingRegistration, record);
  }
  if (!fs.existsSync(config) && !fs.existsSync(file)) {
    record("modules", true, "No source overlays. Checked installed packages.");
    return;
  }
  if (!fs.existsSync(config) && fs.existsSync(business)) return;
  if (!fs.existsSync(config) || !fs.existsSync(file)) {
    record("modules", false, "Check .geex/modules.json and src/app/modules/module-registry.ts");
    return;
  }
  const { modules } = JSON.parse(fs.readFileSync(config, "utf8"));
  if (!modules || typeof modules !== "object" || Array.isArray(modules)) {
    record("modules", false, "Expected a modules object in .geex/modules.json");
    return;
  }
  const source = fs.readFileSync(file, "utf8");
  const missing = new Map();
  for (const [name, entry] of Object.entries(modules)) {
    let error;
    if (!isInstalledTemplate(entry?.template)) error = "Check template in .geex/modules.json";
    else if (typeof entry.path !== "string" || !fs.existsSync(path.join(admin, entry.path, "index.ts"))) {
      error = "Check source path in .geex/modules.json";
    } else {
      const definition = moduleDefinition(name, entry.template, fs.existsSync(path.join(admin, entry.path, name + ".routes.ts")));
      for (const dependency of missingDependencies(manifest, definition)) {
        if (!missing.has(dependency)) missing.set(dependency, name);
      }
      error = missingRegistration(source, name, entry.path, definition);
      if (!error && definition.routesFile && !fs.existsSync(path.join(admin, entry.path, definition.routesFile))) {
        error = "Missing route source " + entry.path + "/" + definition.routesFile;
      }
    }
    record("module." + name, !error, error ?? entry.path);
  }
  for (const [dependency, name] of missing) {
    record("package." + dependency, false,
      `Missing ${dependency} in package.json. Run pnpm exec geex sync ${name} in client/admin/ClientApp, ` +
      "then pnpm install --no-frozen-lockfile at the workspace root. Review package.json and pnpm-lock.yaml, " +
      "then rerun pnpm exec geex check in client/admin/ClientApp.");
  }
}
