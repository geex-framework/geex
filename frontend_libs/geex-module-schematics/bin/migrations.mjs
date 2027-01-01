import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { Kind, parse, visit } from "graphql";
import ts from "typescript";
import { routeDataLine } from "../src/host-names.js";

// Geex 4307f12d / Template 9468f3a3 / Platform 30a9402f. Index by template so renamed installs match.
const originals = JSON.parse(fs.readFileSync(new URL("./v11-obsolete.json", import.meta.url), "utf8"));
const digest = text => createHash("sha256").update(text.replace(/^\uFEFF/, "").replaceAll("\r\n", "\n").trimEnd()).digest("hex");
const slash = file => file.replaceAll("\\", "/");
const blob = "Use geex.blobStorage.list/create/delete or deleteBlobObject(ids: $ids).";
const tenant = "Select code, name, isEnabled from TenantCheckResult or use geex.authorization.checkTenant.";

function knownPaths(admin) {
  const file = path.join(admin, ".geex/modules.json");
  const modules = fs.existsSync(file) ? JSON.parse(fs.readFileSync(file, "utf8")).modules : {};
  const entries = new Map();
  for (const [source, hashes] of Object.entries(originals)) {
    const [template, ...suffix] = source.split("/");
    const roots = template === "shared" ? ["src/app/shared"] : [
      "src/app/modules/" + template,
      ...(template === "authentication" ? ["src/app/features/auth"] : []),
      ...(template === "multi-tenant" ? ["src/app/features/tenant"] : []),
      ...Object.values(modules ?? {}).filter(x => x?.template === template && typeof x.path === "string").map(x => x.path),
    ];
    for (const root of roots) {
      // Only match files discovered by walking src. Never follow paths from a project manifest.
      entries.set(path.resolve(admin, root, ...suffix), { source, hashes });
    }
  }
  return entries;
}

function documents(files) {
  const parsed = new Map();
  const types = new Map();
  for (const file of files) {
    if (!/\.(gql|graphql)$/i.test(file)) continue;
    const text = fs.readFileSync(file, "utf8");
    let doc;
    try { doc = parse(text); } catch { continue; } // Codegen reports syntax errors.
    parsed.set(file, { text, doc });
    for (const definition of doc.definitions) {
      if (definition.kind === Kind.FRAGMENT_DEFINITION)
        types.set(definition.name.value, definition.typeCondition.name.value);
    }
  }
  return { parsed, types };
}

function incompatibleOperation(doc, types) {
  if (!doc) return;
  const oldTenant = name => types.has(name) ? types.get(name) === "Tenant" : name === "TenantBrief";
  const hints = new Set();
  visit(doc, {
    Field(field) {
      if (field.name.value === "deleteBlobObject" && field.arguments.some(a => a.name.value === "request")) hints.add(blob);
      if (field.name.value === "checkTenant" && field.selectionSet?.selections.some(x =>
        (x.kind === Kind.FRAGMENT_SPREAD && oldTenant(x.name.value)) ||
        (x.kind === Kind.INLINE_FRAGMENT && x.typeCondition?.name.value === "Tenant") ||
        (x.kind === Kind.FIELD && ["id", "createdOn"].includes(x.name.value)))) hints.add(tenant);
    },
  });
  return [...hints].join(" ");
}

function guidance(source) {
  if (source.startsWith("multi-tenant/")) return "Import tenant management operations from @geexcode/geex-extensions-multi-tenant.";
  if (source.includes("org-")) return "Use the identity org-tree-select widget and review its selection options.";
  if (source.startsWith("authentication/")) return "Review login routes and remove the old lock/register-result page if unused.";
  if (source.includes("/resolvers/")) return "Review the startup and route guards in the current host.";
  if (source.includes("blob-storage.routes")) return "Register blob-storage.routes.ts at the module root.";
  if (source.startsWith("blob-storage/")) return blob;
  if (source.startsWith("shared/graphql/mutations")) return tenant;
  if (source.startsWith("shared/graphql/subscriptions")) return "Use geex.messaging for notifications.";
  return "Migrate imports to the module API and regenerate clients from the current operations.";
}

function* sources(dir) {
  if (!fs.existsSync(dir) || fs.lstatSync(dir).isSymbolicLink()) return;
  for (const item of fs.readdirSync(dir, { withFileTypes: true })) {
    const file = path.join(dir, item.name);
    if (item.isDirectory() && !["node_modules", ".git"].includes(item.name)) yield* sources(file);
    if (item.isFile() && /\.(?:[cm]?[tj]sx?|vue|gql|graphql)$/i.test(item.name)) yield file;
  }
}

function findConsumers(admin, files, candidates) {
  const config = ["tsconfig.app.json", "tsconfig.json"].map(x => path.join(admin, x)).find(fs.existsSync);
  const options = config ? ts.getParsedCommandLineOfConfigFile(config, {}, {
    ...ts.sys, onUnRecoverableConfigFileDiagnostic(error) { throw new Error(String(error.messageText)); },
  }).options : {};
  const canonical = file => ts.sys.useCaseSensitiveFileNames ? slash(file) : slash(file).toLowerCase();
  const references = new Map();
  for (const item of candidates.values()) {
    const name = canonical(item.file).replace(/\.ts$/, "");
    if (!references.has(name)) references.set(name, []);
    references.get(name).push(item);
  }
  for (const file of files) {
    if (candidates.has(file)) continue;
    const text = fs.readFileSync(file, "utf8");
    const specifiers = ts.preProcessFile(text, true, true).importedFiles.map(x => x.fileName);
    for (const match of text.matchAll(/["']([^"'\s]+\.gql(?:\.ts)?)(?:\?[^"']*)?["']/g)) specifiers.push(match[1]);
    for (const spec of new Set(specifiers)) {
      const resolved = ts.resolveModuleName(spec, file, options, ts.sys).resolvedModule?.resolvedFileName;
      const name = canonical(resolved ?? path.resolve(path.dirname(file), spec)).replace(/\.ts$/, "");
      for (const item of references.get(name) ?? []) {
        item.reason = "referenced by " + slash(path.relative(admin, file));
      }
    }
  }
}

export function obsoleteFiles(admin) {
  const known = knownPaths(admin);
  const files = [...sources(path.join(admin, "src"))];
  const { parsed, types } = documents(files);
  const candidates = new Map();
  for (const file of files) {
    const entry = known.get(file);
    const document = parsed.get(file);
    if (!entry && /\.[cm]?[tj]sx?$/i.test(file) && !file.endsWith(".gql.ts")) {
      const source = fs.readFileSync(file, "utf8");
      const singleton = routeDataLine(source, file, "singleton");
      const pageIcon = routeDataLine(source, file, "pageIcon");
      const hints = [];
      if (singleton) hints.push(`Line ${singleton}: data.singleton is ignored. For one tab per path use data: { tab: { reuse: "path" } }. Review other reuse modes for false.`);
      if (pageIcon) hints.push(`Line ${pageIcon}: remove data.pageIcon for standard pages. Use prefixIcon for the menu and suffixIcon for the page type. Set both to false for text only.`);
      if (hints.length) candidates.set(file, { file, hash: digest(source), reason: "review route manually", hint: hints.join(" ") });
    }
    if (!entry && !document) continue;
    const incompatible = incompatibleOperation(document?.doc, types);
    // A shared fragment can be migrated without changing the operation that spreads it.
    if (!incompatible && (!entry || entry.source === "shared/graphql/mutations.gql")) continue;
    const hash = digest(document?.text ?? fs.readFileSync(file, "utf8"));
    const original = entry?.hashes.includes(hash);
    // Retired UI paths require manual review even after customization. A current
    // document or a regenerated client may legitimately reuse a GraphQL path.
    const retiredUi = entry && !/\.gql(?:\.ts)?$/.test(entry.source);
    if (!retiredUi && !original && !incompatible) continue;
    const hint = incompatible || guidance(entry.source);
    const reason = retiredUi ? "review UI manually" : original ? "" : "customized or unknown source";
    candidates.set(file, { file, hash, hint, reason });
  }
  for (const file of files) {
    if (!file.endsWith(".gql.ts")) continue;
    const source = file.slice(0, -3);
    if (fs.existsSync(source) && !candidates.has(source)) {
      // The client belongs to a current, possibly customized document.
      candidates.delete(file);
    } else if (candidates.has(source) && !candidates.has(file)) {
      candidates.set(file, { file, hint: candidates.get(source).hint, reason: "customized or unknown client" });
    }
  }
  if (candidates.size) findConsumers(admin, files, candidates);
  return [...candidates.values()].map(item => ({ ...item, relative: slash(path.relative(admin, item.file)) }));
}

export function checkLoggingMigration({ root, api }, record) {
  const directory = path.resolve(root, path.dirname(api));
  const files = fs.readdirSync(directory, { withFileTypes: true })
    .filter(item => item.isFile() && /^appsettings(?:\..+)?\.json$/i.test(item.name));
  const sections = new Map();
  for (const { name } of files) {
    const result = ts.parseConfigFileTextToJson(name, fs.readFileSync(path.join(directory, name), "utf8"));
    if (result.error) continue;
    const section = new Map();
    function collect(value, prefix = "") {
      for (const [key, entry] of Object.entries(value ?? {})) {
        const full = prefix + key.toLowerCase();
        if (full.startsWith("logging:elasticsearch:")) section.set(full.split(":")[2], entry);
        else if (entry && typeof entry === "object" && ["logging", "logging:elasticsearch"].includes(full))
          collect(entry, full + ":");
      }
    }
    collect(result.config);
    if (section.size) sections.set(name, section);
  }
  const explicit = section => /^(true|false)$/i.test(String(section?.get("autoregistertemplate")));
  const base = [...sections].find(([name]) => name.toLowerCase() === "appsettings.json")?.[1];
  for (const [name, section] of sections) {
    if (explicit(section) || explicit(base) || (base && base !== section)) continue;
    const file = slash(path.relative(root, path.join(directory, name)));
    record("migration.logging", true,
      file + " has Elasticsearch settings. Logging:Elasticsearch:AutoRegisterTemplate defaults to false in v11. " +
      "Set it to true if the host manages the index template. Check deployment overrides.", "warning");
  }
}
