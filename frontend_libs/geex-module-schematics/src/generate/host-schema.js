const { strings } = require("@angular-devkit/core");
const { SchematicsException } = require("@angular-devkit/schematics");
const {
  assertValidSchema, buildClientSchema, buildSchema, getIntrospectionQuery, getNamedType,
  isInputObjectType, isRequiredInputField, Kind, parse, print, separateOperations, validate,
} = require("graphql");
const fs = require("node:fs");
const path = require("node:path");
const { toCamelAlias } = require("../template-utils");

const admin = "client/admin/ClientApp";

function contractNames({ entity, module }) {
  const query = strings.camelize(entity);
  return {
    queries: [query, query + "ById"],
    mutations: ["create" + entity, "edit" + entity],
    types: [entity, entity + "CollectionSegment", "Query" + entity + "Request",
      "Create" + entity + "Request", "Edit" + entity + "Request", module + "Permission"],
  };
}

function checkServerRegistration({ project, module }, root, read) {
  const folder = "server/" + project + ".Core";
  const ns = project + "." + module + ".Core";
  const file = ns + ".csproj";
  const expected = path.resolve(root, "server/modules", project + "." + module, ns, file);
  const source = read(folder + "/" + project + ".Core.csproj").replace(/<!--[\s\S]*?-->/g, "");
  const references = [...source.matchAll(/<ProjectReference\b[^>]*\bInclude\s*=\s*["']([^"']+)["']/g)];
  if (!references.some(([, include]) => path.resolve(root, folder, include.replaceAll("\\", "/")) === expected)) {
    throw new SchematicsException("Missing ProjectReference to " + file);
  }
  const startup = read(folder + "/Core.Module.cs").replace(/\/\/[^\n]*|\/\*[\s\S]*?\*\//g, "").replace(/\s/g, "");
  const target = ns + "." + module + "Module";
  if (![...startup.matchAll(/\[DependsOn\((.*?)\)\]/g)].some(([, args]) =>
    args.replaceAll("global::", "").includes("typeof(" + target + ")"))) {
    throw new SchematicsException("Missing DependsOn for " + target);
  }
}

async function readHost(tree, source) {
  let label = admin + "/.graphqlrc.yml";
  try {
    if (!source) {
      const { configuration } = await import("../../bin/graphql.mjs");
      const { endpoint } = await configuration(path.resolve(admin));
      if (!endpoint) throw new Error("No configured GraphQL endpoint");
      source = endpoint;
    }
    let schema;
    if (/^https?:\/\//i.test(source)) {
      const url = new URL(source);
      label = url.origin + url.pathname;
      const response = await fetch(url, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ query: getIntrospectionQuery({ descriptions: false }) }),
        signal: AbortSignal.timeout(15000),
      });
      if (!response.ok) throw new Error("HTTP " + response.status);
      const result = await response.json();
      if (result.errors?.length || !result.data?.__schema) throw new Error("Incomplete introspection");
      schema = buildClientSchema(result.data);
    } else {
      label = source;
      const text = path.isAbsolute(source) || source.split(/[\\/]/).includes("..")
        ? fs.readFileSync(source, "utf8") : tree.readText(source);
      schema = buildSchema(text);
    }
    assertValidSchema(schema);
    return { schema, label };
  } catch (error) {
    throw new SchematicsException("Cannot read the host GraphQL schema from " + label + ". " +
      error.message + ". Start the matching host or pass --schema <server.graphql>.");
  }
}

// A saved manifest alone cannot claim a name already exposed by another provider.
// Check the registered module's previous operations against the pre-change schema.
function ownsContract(schema, spec, { queries: [query, byId], mutations }, previousDocument) {
  if (validate(schema, parse(previousDocument)).length) return false;
  const read = schema.getQueryType().getFields();
  const write = schema.getMutationType()?.getFields();
  if (!write || getNamedType(read[query].type).name !== spec.entity + "CollectionSegment" ||
      getNamedType(read[byId].type).name !== spec.entity ||
      mutations.some(key => getNamedType(write[key].type).name !== spec.entity)) return false;
  const permissions = schema.getType(spec.module + "Permission");
  if (!permissions) return true;
  const alias = toCamelAlias(strings.dasherize(spec.module));
  return [alias + "_query_" + query, ...mutations.map(key => alias + "_mutation_" + key)]
    .every(key => permissions.getValue?.(key));
}

// GraphQL validates the operation's variable type, but its actual input fields arrive at execution.
function checkPreviousInputs(schema, { entity, fields }, label, contract) {
  const scalars = { string: "String", int: "Int", bool: "Boolean", decimal: "Decimal" };
  const inputs = {
    Create: new Map(),
    Edit: new Map([["id", "String!"], ["revision", "String!"]]),
    Query: new Map(),
  };
  for (const field of fields) {
    const key = strings.camelize(field.name);
    const type = scalars[field.type];
    inputs.Create.set(key, field.create === "required" ? type + "!" : type);
    if (field.edit !== "omit") inputs.Edit.set(key, type);
    if (field.filter) inputs.Query.set(key, type);
  }
  for (const [kind, expected] of Object.entries(inputs)) {
    const name = kind + entity + "Request";
    const input = schema.getType(name);
    const mismatch = reason => {
      throw new SchematicsException(`Input ${name}${reason} in ${label}. ` +
        `Check ${contract} and pass the pre-change schema using --schema <server.graphql>.`);
    };
    if (!isInputObjectType(input)) mismatch(" must be an input object");
    const actual = input.getFields();
    for (const [key, type] of expected) {
      const found = actual[key]?.type.toString();
      if (type !== found) mismatch(`.${key} is ${found ?? "missing"}, expected ${type}`);
    }
    for (const field of Object.values(actual)) {
      if (!expected.has(field.name) && isRequiredInputField(field)) mismatch(`.${field.name} is an extra required field`);
    }
  }
}

// A valid operation can still point to the wrong root or swap two variables of the same type.
function checkOperations(file, source, expected) {
  const actual = parse(source).definitions.filter(d => d.kind === Kind.OPERATION_DEFINITION);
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

function validateCurrentOperations(schema, file, source, expected, fragments) {
  checkOperations(file, source, expected);
  const document = parse(source);
  const operations = separateOperations({ ...document, definitions: [...document.definitions, ...fragments] });
  for (const operation of Object.values(operations)) {
    const errors = validate(schema, operation);
    if (errors.length) throw new SchematicsException(file + ": " + errors.map(error => error.message).join(", "));
  }
}

async function checkHostSchema(tree, spec, contract, source, previousDocument, file, fragments) {
  const { schema, label } = await readHost(tree, source);
  const names = contractNames(spec);
  const roots = [[schema.getQueryType(), names.queries], [schema.getMutationType(), names.mutations]];
  if (previousDocument !== undefined) {
    if (ownsContract(schema, spec, names, previousDocument)) {
      checkPreviousInputs(schema, spec, label, contract);
      return validateCurrentOperations(schema, file, tree.readText(file), previousDocument, fragments);
    }
    const required = roots.flatMap(([root, fields]) => fields.map(field => root ? root.name + "." + field : field));
    throw new SchematicsException("The original " + spec.module + " contract does not match the host schema from " + label +
      ". Check " + required.join(", ") + " for " + contract +
      ". Start the host with the existing module or pass its pre-change schema using --schema <server.graphql>.");
  }

  const conflicts = [];
  for (const [root, fields] of roots) {
    if (!root) continue;
    for (const name of fields) {
      const field = root.getFields()[name];
      if (field) conflicts.push(root.name + "." + name + " -> " + field.type);
    }
  }
  for (const name of names.types) if (schema.getType(name)) conflicts.push(name);
  if (!conflicts.length) return;
  throw new SchematicsException("GraphQL names already owned by " + label + ": " + conflicts.join(", ") +
    ". Check entity '" + spec.entity + "' and module '" + spec.module + "' in " + contract + ".");
}

module.exports = { checkOperations, checkHostSchema, checkServerRegistration, contractNames };
