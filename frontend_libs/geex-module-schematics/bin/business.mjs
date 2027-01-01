import fs from "node:fs";
import path from "node:path";
import { strings } from "@angular-devkit/core";
import ts from "typescript";
import { render, validate } from "../src/generate/index.js";
import { checkOperations, checkServerRegistration } from "../src/generate/host-schema.js";
import { toCamelAlias } from "../src/template-utils.js";

const read = file => fs.readFileSync(file, "utf8");

function initializer(source, name) {
  const expression = source.statements.filter(ts.isVariableStatement)
    .flatMap(s => [...s.declarationList.declarations])
    .find(d => d.name.text === name)?.initializer;
  return expression && (ts.isAsExpression(expression) || ts.isSatisfiesExpression(expression))
    ? expression.expression : expression;
}

function property(node, key) {
  const fields = node?.properties?.filter(p => p.name?.text === key);
  return fields?.length === 1 ? fields[0].initializer : undefined;
}

function checkClient(folder, name, entity, permissions, review) {
  function source(relative) {
    const file = path.join(folder, relative);
    return ts.createSourceFile(file, read(file), ts.ScriptTarget.Latest, true);
  }
  const alias = toCamelAlias(name);
  const routes = initializer(source(name + ".routes.ts"), alias + "Routes");
  const menu = initializer(source("index.ts"), "menuContribution")?.elements;
  const permissionKey = value => value?.expression?.text === "AppPermission" ? value.name?.text : undefined;
  const matching = menu?.filter(m => property(m, "link")?.text === "/" + name);
  if (matching?.length !== 1 || permissionKey(property(matching[0], "acl")) !== permissions.query) {
    throw new Error("Check menu link and query permission in " + name + "/index.ts");
  }
  function guarded(route, keys) {
    const missing = value => !value || value.kind === ts.SyntaxKind.NullKeyword || value.text === "undefined" || value.elements?.length === 0;
    const activate = property(route, "canActivate");
    if (missing(activate)) return false;
    if (!activate.elements) return undefined;
    const custom = activate.elements.filter(g => g.text !== "aclCanActivate");
    const bindings = custom.map(g => g.arguments?.length === 1 && permissionKey(g.arguments[0]));
    const coversRequired = () => keys.every(key => bindings.includes(key));
    let needsReview = custom.length > 0;
    if (custom.length !== activate.elements.length) {
      const guard = property(property(route, "data"), "guard");
      if (missing(guard)) return false;
      const roles = ts.isObjectLiteralExpression(guard) ? property(guard, "role") : guard;
      const mode = property(guard, "mode");
      const ability = property(guard, "ability");
      const except = property(guard, "except");
      // Delon wraps a scalar guard but uses an object's role and ability arrays as supplied.
      if ([roles, ability].some(value => value && value !== guard && (permissionKey(value) ||
          ts.isLiteralExpression(value) || ts.isBooleanLiteral(value) || ts.isObjectLiteralExpression(value)))) return false;
      // All canActivate guards must pass. Delon can add restrictions to a complete project guard.
      if (coversRequired()) return undefined;
      // Delon replaces the role result with an ability check and applies except last.
      if (missing(roles) || ability?.elements?.length || except?.kind === ts.SyntaxKind.TrueKeyword) return false;
      if (ability && !ability.elements) return undefined;
      // A dynamic modifier needs review, but cannot supply a missing permission.
      if (except && except.kind !== ts.SyntaxKind.FalseKeyword) needsReview = true;
      if (roles.elements?.length > 1) {
        if (mode && !ts.isStringLiteral(mode)) needsReview = true;
        else if (mode?.text !== "allOf") return false;
      }
      const direct = (roles.elements ?? [roles]).map(permissionKey);
      if (direct.every(Boolean) && !direct.some(key => keys.includes(key))) return false;
      bindings.push(...direct);
    }
    // A project guard can supply part of the required permissions independently of Delon.
    if (!bindings.every(Boolean)) return undefined;
    if (!coversRequired()) return false;
    return needsReview ? undefined : true;
  }
  const checkRoute = (url, component, keys) => {
    const entries = routes?.elements?.filter(r => property(r, "path")?.text === url);
    const guard = guarded(entries?.[0], keys);
    if (entries?.length !== 1 || property(entries[0], "component")?.text !== entity + component ||
        guard === false) {
      throw new Error("Check route " + name + "/" + url + " and permission " + keys.join(", "));
    }
    if (guard === undefined) review.push(name + "/" + url + " requires " + keys.join(", "));
    if (component === "EditPage" && !property(entries[0], "canDeactivate")?.elements?.some(g => g.text === "canLeaveGeexEdit")) {
      throw new Error("Check unsaved changes guard for " + name + "/" + url);
    }
    if (url === "edit/:id" && property(property(property(entries[0], "data"), "tab"), "reuse")?.text !== "path") {
      throw new Error("Check tab reuse by path for " + name + "/" + url);
    }
  };
  checkRoute("", "ListPage", [permissions.query]);
  checkRoute("edit", "EditPage", [permissions.create]);
  checkRoute("edit/:id", "EditPage", [permissions.query, permissions.edit]);
  for (const locale of ["zh-CN", "en-US"]) {
    const labels = source("i18n/" + locale + ".ts").statements.find(ts.isExportAssignment)?.expression;
    for (const key of Object.values(permissions)) {
      if (!property(property(labels, "permissionLabels"), key)?.text?.trim()) {
        throw new Error("Missing " + locale + " permission label " + key);
      }
    }
  }
}

function declaredPermission(source, type, member, value) {
  const declaration = source.split(type + member).slice(1).find(d => d.startsWith("{") || d.startsWith("=>"));
  if (!declaration) return false;
  const ctor = ["{get;}=new(", "{get;}=new" + type + "("].find(prefix => declaration.startsWith(prefix));
  if (!ctor) return undefined;
  const arg = declaration.slice(ctor.length).split(");", 1)[0];
  if (!arg || arg === "null") return false;
  if (!arg.startsWith('"') || arg.indexOf('"', 1) !== arg.length - 1) return undefined;
  return arg === '"' + value + '"';
}

function fieldPermissions(source) {
  // Only the fluent configuration on this field can supply its authorization.
  const fields = new Map();
  for (const [, , method, chain] of source.matchAll(/\.Field\((\w+)=>\1\.(\w+)\([^;]*?\)\)([^;]*)/g)) {
    fields.set(method, chain.match(/\.Authorize\((?:policy:)?([^,)]*)/)?.[1].replace(/!$/, ""));
  }
  return fields;
}

function checkModule(root, name, spec, registry, registration, owners, review) {
  validate(spec, owners);
  const { project, module, entity } = spec;
  if (strings.dasherize(module) !== name) throw new Error("Manifest name does not match " + module);
  const problem = registration(registry, name);
  if (problem) throw new Error(problem);

  checkServerRegistration(spec, root, file => read(path.join(root, file)));
  const ns = project + "." + module;
  const core = path.join(root, "server/modules", ns, ns + ".Core");
  const sources = render(spec, "");
  for (const relative of Object.keys(sources)) {
    if (!fs.existsSync(path.join(root, relative))) throw new Error("Missing generated source " + relative);
  }
  const folder = path.join(root, "client/admin/ClientApp/src/app/modules", name);
  const operation = strings.camelize(entity);
  const alias = toCamelAlias(name);
  const permissions = {
    query: alias + "_query_" + operation,
    create: alias + "_mutation_create" + entity,
    edit: alias + "_mutation_edit" + entity,
  };
  checkClient(folder, name, entity, permissions, review);
  const documents = "client/admin/ClientApp/src/app/modules/" + name + "/graphql/operations.gql";
  checkOperations(documents, read(path.join(root, documents)), sources[documents]);

  // Keep permission literals intact. Text in a description must not be read as code or comments.
  const csharp = file => read(path.join(core, file))
    .replace(/"(?:\\.|[^"\\])*"|\/\/[^\n]*|\/\*[\s\S]*?\*\/|\s+/g,
      token => token[0] !== '"' ? "" : /^"\w+"$/.test(token) ? token : '""');
  const declarations = csharp(module + ".Permission.cs");
  const query = fieldPermissions(csharp("Gql/" + entity + ".Query.cs"));
  const mutation = fieldPermissions(csharp("Gql/" + entity + ".Mutation.cs"));
  const permission = module + "Permission";
  const qualified = ns + ".Core." + permission;
  for (const [key, member, type, methods] of [
    [permissions.query, "Query", query, [entity, entity + "ById"]],
    [permissions.create, "Create", mutation, ["Create" + entity]],
    [permissions.edit, "Edit", mutation, ["Edit" + entity]],
  ]) {
    const declared = declaredPermission(declarations, permission, member, key.slice(alias.length + 1));
    if (declared === false) throw new Error("Check " + permission + "." + member + " for " + key);
    if (declared === undefined) review.push(permission + "." + member + " requires " + key);
    for (const method of methods) {
      const policy = type.get(method);
      // A method in the same C# type can shadow the unqualified permission class.
      if (policy === '"' + key + '"' || policy === "global::" + qualified + "." + member || policy === qualified + "." + member ||
          (!type.has(permission) && policy === permission + "." + member)) continue;
      if (!policy || policy === "null" || policy === "default" || /^"\w*"$|Permission\.\w+$/.test(policy)) {
        throw new Error("Check " + method + " authorization for " + key);
      }
      review.push(method + " requires " + key);
    }
  }
}

export function checkBusiness(root, folder, registry, registration, record) {
  const owners = new Map();
  for (const file of fs.readdirSync(folder).filter(x => x.endsWith(".json"))) {
    const name = path.basename(file, ".json");
    try {
      const spec = JSON.parse(read(path.join(folder, file)));
      const review = [];
      checkModule(root, name, spec, registry, registration, owners, review);
      const summary = spec.project + "." + spec.module + " / " + spec.entity;
      const message = review.length ? summary + ". Verify manually. " + review.join(". ") : summary;
      record("business." + name, true, message, review.length ? "warning" : undefined);
    } catch (error) {
      record("business." + name, false, file + " - " + error.message);
    }
  }
}
