const { posix } = require("node:path");
const ts = require("typescript");
const { strings } = require("@angular-devkit/core");
const { SchematicsException } = require("@angular-devkit/schematics");
const { moduleDefinition } = require("./template-utils");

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
  return { file, root, unwrap };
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

function findProperty(object, key, unwrap, seen = new Set()) {
  if (!object?.properties || seen.has(object)) return;
  seen.add(object);
  // Later fields override the data inherited from a shared route.
  for (let i = object.properties.length - 1; i >= 0; i--) {
    const field = object.properties[i];
    if (ts.isSpreadAssignment(field)) {
      const inherited = findProperty(unwrap(field.expression), key, unwrap, seen);
      if (inherited) return inherited;
    } else if ((field.name?.text ?? unwrap(field.name?.expression)?.text) === key) {
      return field;
    }
  }
}

function checkHostNames(read, modules, definition) {
  const { entry: route, localeKey: key, registration } = typeof definition === "string"
    ? moduleDefinition(strings.dasherize(definition)) : definition;
  const routes = posix.join(modules, "../app.routes.ts");
  const source = read(routes);
  if (source && registration === "menu") {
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
    if (findProperty(root, key, unwrap)) {
      throw new SchematicsException(`Host i18n key ${key} already exists in ${file}. Choose a different module name.`);
    }
  }
}

exports.checkHostNames = checkHostNames;

// Recognize route literals without treating unrelated data objects or comments as retired routes.
function routeDataLine(source, path, key) {
  if (!source.includes(key)) return;
  const { file, unwrap } = literal(source, path, "routes");
  const routeKeys = new Set(["component", "loadComponent", "loadChildren", "redirectTo", "children", "canActivate", "resolve"]);
  function inRoutes(node) {
    for (let owner = node.parent; owner; owner = owner.parent) {
      if (ts.isVariableDeclaration(owner) && /routes$/i.test(owner.name.getText(file))) return true;
      if (owner.type && /\b(?:Geex)?Routes?\b/.test(owner.type.getText(file))) return true;
      if (ts.isCallExpression(owner) && /\b(provideRouter|forChild|forRoot|provideRoutes)$/.test(owner.expression.getText(file))) return true;
    }
    return false;
  }
  return ts.forEachChild(file, function visit(node) {
    if (ts.isObjectLiteralExpression(node) && node.properties.some(p => ["path", "matcher"].includes(p.name?.text)) &&
        (node.properties.some(p => routeKeys.has(p.name?.text)) || inRoutes(node))) {
      const data = findProperty(node, "data", unwrap);
      if (data && findProperty(unwrap(data.initializer ?? data.name), key, unwrap))
        return file.getLineAndCharacterOfPosition(data.getStart(file)).line + 1;
    }
    return ts.forEachChild(node, visit);
  });
}

exports.routeDataLine = routeDataLine;
