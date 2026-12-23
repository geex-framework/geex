const { posix } = require("node:path");
const ts = require("typescript");
const { strings } = require("@angular-devkit/core");
const { SchematicsException } = require("@angular-devkit/schematics");

// Resolve local, static definitions only. Never import or run the target application's configuration.
function literal(source, path, declaration) {
  const file = ts.createSourceFile(path, source, ts.ScriptTarget.Latest, true);
  const locals = new Map();
  for (const statement of file.statements) {
    if (ts.isVariableStatement(statement)) {
      for (const decl of statement.declarationList.declarations) locals.set(decl.name.text, decl.initializer);
    }
    if (ts.isExportAssignment(statement)) locals.set("default", statement.expression);
  }
  const unwrap = node => {
    const seen = new Set();
    while (node && !seen.has(node)) {
      seen.add(node);
      if (ts.isIdentifier(node)) node = locals.get(node.text);
      else if (ts.isAsExpression(node) || ts.isSatisfiesExpression(node) || ts.isParenthesizedExpression(node)) node = node.expression;
      else return node;
    }
  };
  const root = unwrap(locals.get(declaration) ?? locals.get("default"));
  return { root, unwrap };
}

function hasRoute(routes, name, unwrap, seen = new Set()) {
  if (!routes?.elements || seen.has(routes)) return false;
  seen.add(routes);
  for (const item of routes.elements) {
    if (ts.isSpreadElement(item)) {
      if (hasRoute(unwrap(item.expression), name, unwrap, seen)) return true;
      continue;
    }
    const route = unwrap(item);
    const field = key => unwrap(route?.properties?.find(p => p.name?.text === key)?.initializer);
    const path = field("path")?.text;
    if (path === name || (path === "" && hasRoute(field("children"), name, unwrap, seen))) return true;
  }
  return false;
}

function hasKey(object, key, unwrap, seen = new Set()) {
  if (!object?.properties || seen.has(object)) return false;
  seen.add(object);
  return object.properties.some(p => ts.isSpreadAssignment(p)
    ? hasKey(unwrap(p.expression), key, unwrap, seen)
    : (p.name?.text ?? unwrap(p.name?.expression)?.text) === key);
}

function checkHostNames(read, modules, input) {
  const route = strings.dasherize(input);
  const key = strings.classify(route);
  const routes = posix.join(modules, "../app.routes.ts");
  const source = read(routes);
  // These built-ins do not add a route to authenticatedModuleChildren.
  if (source && route !== "authentication" && route !== "favorites") {
    const { root, unwrap } = literal(source, routes, "routes");
    if (hasRoute(root, route, unwrap)) {
      throw new SchematicsException(`Host route /${route} already exists in ${routes}. Choose a different module name.`);
    }
  }
  for (const locale of ["zh-CN", "en-US"]) {
    const file = posix.join(modules, "core/i18n", locale, "index.ts");
    const pack = read(file);
    if (!pack) continue;
    const { root, unwrap } = literal(pack, file, "default");
    if (hasKey(root, key, unwrap)) {
      throw new SchematicsException(`Host i18n key ${key} already exists in ${file}. Choose a different module name.`);
    }
  }
}

exports.checkHostNames = checkHostNames;
