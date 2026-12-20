import fs from "node:fs";
import path from "node:path";
import { strings } from "@angular-devkit/core";
import ts from "typescript";
import { Kind, parse, print } from "graphql";
import { render, validate } from "../src/generate/index.js";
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

function checkClient(folder, name, entity, permissions) {
  function source(relative) {
    const file = path.join(folder, relative);
    return ts.createSourceFile(file, read(file), ts.ScriptTarget.Latest, true);
  }
  const alias = toCamelAlias(name);
  const routes = initializer(source(name + ".routes.ts"), alias + "Routes");
  const menu = initializer(source("index.ts"), "menuContribution")?.elements;
  const hasPermission = (value, key) => value?.expression?.text === "AppPermission" && value.name?.text === key;
  const matching = menu?.filter(m => property(m, "link")?.text === "/" + name);
  if (matching?.length !== 1 || !hasPermission(property(matching[0], "acl"), permissions.query)) {
    throw new Error("Check menu link and query permission in " + name + "/index.ts");
  }
  const checkRoute = (url, component, keys) => {
    const entries = routes?.elements?.filter(r => property(r, "path")?.text === url);
    const guards = property(entries?.[0], "canActivate")?.elements;
    if (entries?.length !== 1 || property(entries[0], "component")?.text !== entity + component ||
        !keys.every(key => guards?.some(g => g.expression?.text === "requireAccess" && hasPermission(g.arguments?.[0], key)))) {
      throw new Error("Check route " + name + "/" + url + " and permission " + keys.join(", "));
    }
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

// A valid operation can still point to the wrong root or swap two variables of the same type.
function checkOperations(file, expected) {
  const actual = parse(read(file)).definitions.filter(d => d.kind === Kind.OPERATION_DEFINITION);
  for (const operation of parse(expected).definitions.filter(d => d.kind === Kind.OPERATION_DEFINITION)) {
    const name = operation.name.value;
    const matches = actual.filter(d => d.name?.value === name && d.operation === operation.operation);
    const root = matches[0]?.selectionSet.selections.find(s => s.kind === Kind.FIELD && s.name.value === name && !s.alias);
    if (matches.length !== 1 || !root) throw new Error("Check " + operation.operation + " " + name + " in " + file);
    for (const input of operation.variableDefinitions) {
      const key = input.variable.name.value;
      const binding = matches[0].variableDefinitions.find(v => v.variable.name.value === key);
      const argument = root.arguments.find(a => a.name.value === key);
      if (!binding || print(binding.type) !== print(input.type) || argument?.value.kind !== Kind.VARIABLE ||
          argument.value.name.value !== key) {
        throw new Error("Check " + name + "($" + key + ": " + print(input.type) + ") in " + file);
      }
    }
  }
}

function checkModule(root, name, spec, registry, registration, owners) {
  validate(spec, owners);
  const { project, module, entity } = spec;
  if (strings.dasherize(module) !== name) throw new Error("Manifest name does not match " + module);
  const problem = registration(registry, name);
  if (problem) throw new Error(problem);

  const host = path.join(root, "server", project + ".Core");
  const ns = project + "." + module;
  const csproj = ns + ".Core.csproj";
  const core = path.join(root, "server/modules", ns, ns + ".Core");
  const projectFile = read(path.join(host, project + ".Core.csproj")).replace(/<!--[\s\S]*?-->/g, "");
  const references = [...projectFile.matchAll(/<ProjectReference\b[^>]*\bInclude\s*=\s*["']([^"']+)["']/g)];
  if (!references.some(([, include]) => path.resolve(host, include.replaceAll("\\", "/")) === path.join(core, csproj))) {
    throw new Error("Missing ProjectReference to " + csproj);
  }
  const startup = read(path.join(host, "Core.Module.cs")).replace(/\/\/[^\n]*|\/\*[\s\S]*?\*\//g, "").replace(/\s/g, "");
  const target = ns + ".Core." + module + "Module";
  if (![...startup.matchAll(/\[DependsOn\((.*?)\)\]/g)].some(([, args]) =>
    args.replaceAll("global::", "").includes("typeof(" + target + ")"))) {
    throw new Error("Missing DependsOn for " + target);
  }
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
  checkClient(folder, name, entity, permissions);
  const documents = "client/admin/ClientApp/src/app/modules/" + name + "/graphql/operations.gql";
  checkOperations(path.join(root, documents), sources[documents]);

  const csharp = file => read(path.join(core, file))
    .replace(/\/\/[^\n]*|\/\*[\s\S]*?\*\//g, "").replace(/\s/g, "");
  const declarations = csharp(module + ".Permission.cs");
  const query = csharp("Gql/" + entity + ".Query.cs");
  const mutation = csharp("Gql/" + entity + ".Mutation.cs");
  for (const [key, member, type, methods] of [
    [permissions.query, "Query", query, [entity, entity + "ById"]],
    [permissions.create, "Create", mutation, ["Create" + entity]],
    [permissions.edit, "Edit", mutation, ["Edit" + entity]],
  ]) {
    const permission = module + "Permission";
    const value = key.slice(alias.length + 1);
    if (!declarations.includes(permission + member + '{get;}=new("' + value + '")')) {
      throw new Error("Check " + permission + "." + member + " for " + key);
    }
    for (const method of methods) {
      const pattern = new RegExp("\\.Field\\((\\w+)=>\\1\\." + method + "\\(default!?\\)\\)\\.Authorize\\(" + permission + "\\." + member + "\\)");
      if (!pattern.test(type)) throw new Error("Check " + method + " authorization for " + key);
    }
  }
}

export function checkBusiness(root, folder, registry, registration, record) {
  const owners = new Map();
  for (const file of fs.readdirSync(folder).filter(x => x.endsWith(".json"))) {
    const name = path.basename(file, ".json");
    try {
      const spec = JSON.parse(read(path.join(folder, file)));
      checkModule(root, name, spec, registry, registration, owners);
      record("business." + name, true, spec.project + "." + spec.module + " / " + spec.entity);
    } catch (error) {
      record("business." + name, false, file + " - " + error.message);
    }
  }
}
