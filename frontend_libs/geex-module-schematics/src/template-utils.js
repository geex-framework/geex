const { strings } = require("@angular-devkit/core");
const { posix } = require("node:path");
const ts = require("typescript");
const { apply, applyTemplates, forEach, move, SchematicsException, url } = require("@angular-devkit/schematics");

const { version: packageVersion } = require("../package.json");

const overlays = {
  identity: { related: ["authentication", "favorites", "messaging"] },
  "blob-storage": {},
  backups: { related: ["messaging"] },
  "approval-flows": { related: ["authentication", "favorites", "messaging"] },
  favorites: { registration: "translations" },
  mocking: {},
  authentication: { registration: "login", related: ["authentication-wechat", "captcha", "identity", "multi-tenant"] },
  settings: { related: ["multi-tenant"] },
  "multi-tenant": {},
  messaging: { related: ["authentication"] },
  "audit-logs": {},
  "background-job": {},
  payments: {},
};
const OVERLAY_TEMPLATES = new Set(Object.keys(overlays));

function isBindingName(alias) {
  if (!ts.isIdentifierText(alias, ts.ScriptTarget.Latest)) return false;
  const token = ts.createScanner(ts.ScriptTarget.Latest, true, ts.LanguageVariant.Standard, alias).scan();
  const keyword = token >= ts.SyntaxKind.FirstKeyword && token <= ts.SyntaxKind.LastFutureReservedWord;
  return !keyword && token !== ts.SyntaxKind.AwaitKeyword && !["eval", "arguments"].includes(alias);
}

function toCamelAlias(name) {
  const dashed = strings.dasherize(name);
  return dashed.replace(/-([a-z])/g, (_, character) => character.toUpperCase()).replace(/^[A-Z]/, character =>
    character.toLowerCase(),
  );
}

function selectTemplate(name) {
  return OVERLAY_TEMPLATES.has(name) ? name : "blank";
}

function isInstalledTemplate(template) {
  return template === "blank" || OVERLAY_TEMPLATES.has(template);
}

function moduleDefinition(name, template = selectTemplate(name), hasCustomRoutes = false) {
  if (!isInstalledTemplate(template)) throw new SchematicsException(`Unknown template '${template}' for '${name}'.`);
  const { registration = "menu", related = [] } = overlays[template] ?? {};
  // Shipped pages reference their own URL and dictionary. A host can supply its own named route entry.
  const entry = template === "blank" || (registration === "menu" && hasCustomRoutes) ? name : template;
  return {
    name, template, registration, entry,
    routesFile: registration === "translations" ? null : entry + ".routes.ts",
    routesExport: toCamelAlias(entry) + "Routes",
    localeKey: strings.classify(entry),
    packages: template === "blank" ? [] : [template, ...related].map(id => "@geexcode/geex-extensions-" + id),
  };
}

function templateVariables(options, name) {
  const camelAlias = toCamelAlias(name);
  return {
    ...strings,
    ...options,
    name,
    className: strings.classify(name),
    camelAlias,
    routesExport: `${camelAlias}Routes`,
    pagesRoutesExport: `${camelAlias}PagesRoutes`,
  };
}

const manifestPath = ".geex/modules.json";

function readManifest(tree, required = true) {
  if (tree.exists(manifestPath)) return JSON.parse(tree.readText(manifestPath));
  if (required) throw new SchematicsException(`Module manifest not found at ${manifestPath}. Run add-module first.`);
  return { modules: {} };
}

function writeManifest(tree, manifest) {
  const text = JSON.stringify(manifest, null, 2) + "\n";
  if (tree.exists(manifestPath)) tree.overwrite(manifestPath, text);
  else tree.create(manifestPath, text);
}

function relocateModuleImports(modules, template, targetPath) {
  const root = "/src/app/modules";
  const absolute = value => posix.join("/", value.replaceAll("\\", "/"));
  const target = absolute(targetPath);
  const destinations = new Map();
  for (const [name, entry] of Object.entries(modules)) {
    if (!entry?.path || !OVERLAY_TEMPLATES.has(entry.template)) continue;
    if (name !== entry.template && modules[entry.template]?.template === entry.template) continue;
    const path = absolute(entry.path);
    const previous = destinations.get(entry.template);
    destinations.set(entry.template, previous === undefined || previous === path ? path : null);
  }
  destinations.set(template, target);

  return file => {
    if (!file.path.endsWith(".ts")) return file;
    const directory = posix.dirname(file.path);
    const original = posix.join(root, template, posix.relative(target, directory));
    const initial = file.content.toString("utf8");
    let text = initial;
    // Use the template's original location to resolve relative imports in generated operations.
    for (const { fileName, pos, end } of ts.preProcessFile(text).importedFiles.reverse()) {
      const alias = fileName.startsWith("@/modules/");
      if (!alias && !fileName.startsWith(".")) continue;
      const source = alias ? posix.join(root, fileName.slice("@/modules/".length)) : posix.join(original, fileName);
      const [module, ...rest] = posix.relative(root, source).split("/");
      const installed = destinations.get(module);
      if (installed === null) {
        throw new SchematicsException(`Multiple installations of '${module}' in ${manifestPath}. Use '${module}' as the name of the installation to import.`);
      }
      const destination = installed ? posix.join(installed, ...rest) : source;
      if (alias && destination === source) continue;
      const relative = posix.relative(directory, destination);
      const specifier = relative.startsWith("../") ? relative : "./" + relative;
      if (specifier === fileName) continue;
      const escaped = specifier.replaceAll(text[pos], "\\" + text[pos]);
      text = text.slice(0, pos + 1) + escaped + text.slice(end + 1);
    }
    return text === initial ? file : { path: file.path, content: Buffer.from(text) };
  };
}

function templateSource({ modules, template, options, name, targetPath, shouldInclude }) {
  const directory = template === "blank" ? "blank" : `extensions/${template}`;
  const transforms = [
    applyTemplates(templateVariables(options, name)),
    move(targetPath),
  ];
  if (shouldInclude) {
    transforms.push(forEach(fileEntry => (shouldInclude(fileEntry.path) ? fileEntry : null)));
  }
  if (template !== "blank") transforms.push(forEach(relocateModuleImports(modules, template, targetPath)));
  return apply(url(`../../files/${directory}`), transforms);
}

module.exports = {
  OVERLAY_TEMPLATES,
  isBindingName,
  isInstalledTemplate,
  moduleDefinition,
  packageVersion,
  readManifest,
  writeManifest,
  selectTemplate,
  templateSource,
  toCamelAlias,
};
