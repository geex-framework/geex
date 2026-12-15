import fs from "node:fs";
import path from "node:path";
import { registeredSource } from "../src/add-module/index.js";
import { selectTemplate } from "../src/template-utils.js";

function missingRegistration(source, name) {
  try {
    if (registeredSource(source, { name }) !== source) {
      return "Incomplete registration in module-registry.ts. Check installedModules, routes, menus and i18n";
    }
  } catch (error) {
    return error.message;
  }
}

export function checkModules({ admin, manifest }, record) {
  const packages = { ...manifest.dependencies, ...manifest.devDependencies };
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
  if (!fs.existsSync(config) && !fs.existsSync(file)) {
    record("modules", true, "No source overlays. Checked installed packages.");
    return;
  }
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
  for (const [name, entry] of Object.entries(modules)) {
    let error;
    if (entry?.template !== selectTemplate(name)) error = "Check template in .geex/modules.json";
    else if (typeof entry.path !== "string" || !fs.existsSync(path.join(admin, entry.path, "index.ts"))) {
      error = "Check source path in .geex/modules.json";
    } else {
      error = missingRegistration(source, name);
    }
    record("module." + name, !error, error ?? entry.path);
  }
}
