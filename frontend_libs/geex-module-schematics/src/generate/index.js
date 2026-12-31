const { normalize, strings } = require("@angular-devkit/core");
const { SchematicsException } = require("@angular-devkit/schematics");
const { isDeepStrictEqual } = require("node:util");
const { Kind, parse } = require("graphql");
const { updateRegistry } = require("../add-module");
const { checkHostNames } = require("../host-names");
const { isBindingName, toCamelAlias } = require("../template-utils");
const { serverFiles } = require("./server");
const { clientFiles } = require("./client");
const { checkHostSchema, checkServerRegistration, contractNames } = require("./host-schema");

const clientSource = "client/admin/ClientApp/src";
const client = `${clientSource}/app/modules`;
const id = /^[A-Z][a-z][A-Za-z0-9]*$/;
const members = ["Edit", "Mapping", "GraphType", "Revision"];
const recordMembers = new Set(["Clone", "EqualityContract", "Equals", "GetHashCode", "PrintMembers", "ToString"]);
const tableMetadata = new Set(["Checked", "Disabled", "Expand", "ShowExpand", "ClassName"]);
const reserved = [...members, "Id", "CreatedOn", "ModifiedOn", "Version", "Delete", "Validate", "Uow", "Constructor", "TypeName"];

function check(condition, message) {
  if (!condition) throw new SchematicsException(message);
}

function keys(value, allowed) {
  check(value && typeof value === "object" && !Array.isArray(value), "Expected an object.");
  for (const key of Object.keys(value)) check(allowed.includes(key), `Unknown contract property: ${key}`);
}

function claimContract(spec, owners) {
  const { queries, mutations, types } = contractNames(spec);
  for (const [kind, names] of [["operation", [...queries, ...mutations]], ["type", types]]) {
    for (const name of names) {
      const key = kind + " " + name;
      check(!owners.has(key), `GraphQL ${key} conflicts between ${owners.get(key)} and ${spec.module}.`);
      owners.set(key, spec.module);
    }
  }
}

function documentNames(file, text, fragments) {
  if (!text.replace(/#.*/g, "").trim()) return [];
  try {
    return parse(text).definitions.flatMap(definition => {
      const { kind, name } = definition;
      if (kind === Kind.FRAGMENT_DEFINITION) fragments?.push(definition);
      if (kind === Kind.OPERATION_DEFINITION && name) return ["operation " + name.value];
      if (kind === Kind.FRAGMENT_DEFINITION) return ["fragment " + name.value];
      return [];
    });
  } catch (error) {
    throw new SchematicsException(`Invalid GraphQL document ${file}: ${error.message}`);
  }
}

function checkHostDocuments(tree, spec, files) {
  const target = `${client}/${strings.dasherize(spec.module)}/graphql/operations.gql`;
  const names = new Set(documentNames(target, files[target]));
  const fragments = [];
  tree.getDir(clientSource).visit(path => {
    if (path === "/" + target || !/\.(gql|graphql)$/i.test(path) || /\/(node_modules|\.git)\//.test(path)) return;
    for (const name of documentNames(path, tree.readText(path), fragments)) {
      check(!names.has(name), `GraphQL ${name} conflicts with ${path}.`);
    }
  });
  return fragments;
}

function validate(spec, owners) {
  keys(spec, ["project", "module", "entity", "title", "fields"]);
  const { project, module, entity, fields, title } = spec;
  check(typeof project === "string" && project.split(".").every(x => /^[A-Z][a-zA-Z0-9]*$/.test(x)), "Expected a project namespace.");
  check([module, entity].every(x => typeof x === "string" && id.test(x) && strings.classify(strings.dasherize(x)) === x), "Use PascalCase for module and entity.");
  for (const name of [module, entity]) {
    const alias = strings.camelize(name);
    check(isBindingName(alias),
      `Name ${name} produces a reserved TypeScript binding: ${alias}.`);
  }
  check(!members.includes(entity), `Entity ${entity} conflicts with a generated member.`);
  check(!["Authentication", "Favorites", "Core"].includes(module), "Reserved Geex module.");
  check(typeof title === "string" && title.trim(), "Expected a nonempty title.");
  check(Array.isArray(fields) && fields.length, "Declare at least one field.");
  const names = new Set([...reserved, entity].map(x => x.toLowerCase()));
  for (const field of fields) {
    keys(field, ["name", "type", "label", "create", "edit", "list", "filter"]);
    const { name, type, label, create, edit, list, filter } = field;
    check(typeof name === "string" && id.test(name) && strings.classify(strings.dasherize(name)) === name && !names.has(name.toLowerCase()), `Invalid, duplicate or reserved field: ${name}`);
    check(!recordMembers.has(name) && name !== `Create${entity}Request` &&
      !(edit !== "omit" && name === `Edit${entity}Request`) && !(filter && name === `Query${entity}Request`),
      `Field ${name} conflicts with a generated request record.`);
    check(!filter || !["Pi", "Ps"].includes(name), `Filter ${name} conflicts with list pagination.`);
    check(!filter || name !== "Sort", `Filter ${name} conflicts with list sorting.`);
    check(!list || !tableMetadata.has(name), `Column ${name} conflicts with STData row metadata.`);
    names.add(name.toLowerCase());
    check(typeof label === "string" && label.trim(), `Missing label for ${name}`);
    check(["string", "decimal", "int", "bool"].includes(type), `Unsupported field type: ${name}`);
    check(["required", "optional"].includes(create) && ["required", "clearable", "omit"].includes(edit),
      `Specify create and edit semantics for ${name}`);
    check(typeof list === "boolean" && typeof filter === "boolean", `Specify list and filter for ${name}`);
  }
  check(fields.some(f => f.filter), "Declare at least one query field.");
  check(fields.some(f => f.list) && fields.some(f => f.edit !== "omit"), "A list column and an editable field are required.");
  if (owners) claimContract(spec, owners);
}

function frameworkReferences(host) {
  const source = host.replace(/<!--[\s\S]*?-->/g, "");
  if (source.includes("Geex.Common.csproj")) {
    return `<ProjectReference Include="../../../geex/framework_modules/Geex.Common/src/Geex.Common.csproj" />
    <ProjectReference Include="../../../geex/framework_modules/Geex.Analyzer/src/Geex.Analyzer.csproj"
                      OutputItemType="Analyzer" ReferenceOutputAssembly="false" PrivateAssets="all" />`;
  }
  const common = source.match(/<PackageReference\b(?=[^>]*\bInclude\s*=\s*["']Geex\.Common["'])[^>]*\/>/)?.[0];
  check(common, "Missing Geex.Common reference in the host.");
  const version = common.match(/\sVersion(?:Override)?\s*=\s*(?:"[^"]+"|'[^']+')/)?.[0] ?? "";
  return `${common}
    <PackageReference Include="Geex.Analyzer"${version} />`;
}

function render(spec, references) {
  const { project, module, entity } = spec;
  const route = strings.dasherize(module);
  const model = {
    ...spec, route, references, alias: toCamelAlias(route), operation: strings.camelize(entity),
    fields: spec.fields.map(f => ({ ...f, key: strings.camelize(f.name) })),
    namespace: `${project}.${module}.Core`,
  };
  const sources = {};
  for (const [root, renderFiles] of [
    [`server/modules/${project}.${module}/${model.namespace}`, serverFiles],
    [`${client}/${route}`, clientFiles],
  ]) {
    for (const [file, text] of Object.entries(renderFiles(model))) sources[`${root}/${file}`] = text.trim() + "\n";
  }
  return sources;
}

// Only replace named field sections. Business code outside them belongs to the project.
function sections(text) {
  const result = new Map();
  const blocks = /^([ \t]*(?:\/\/|#|<!--) <geex:(\w+)>(?: -->)?\n)[\s\S]*?^[ \t]*(?:\/\/|#|<!--) <\/geex:\2>(?: -->)?$/gm;
  for (const match of text.matchAll(blocks)) result.set(match[2], match[0]);
  return result;
}

function upgradeReview(current, baseline, labels) {
  // The callback depends on the generated reader. A project may have customized either one.
  const block = baseline.match(/^  protected override readonly editReview = \{\n[\s\S]*?^  private async readRecord\(id: string\) \{\n[\s\S]*?^  \}$/m)?.[0];
  if (!block) return current;
  const prior = current.includes("geex:reviewLabels>") ? block : block.replace("    project: editable,\n", "")
    .replace("    labels: () => ({\n" + labels + "\n    }),", "    labels: () => this.labels.fields,");
  if (prior !== block && current.split(prior).length === 2) return current.replace(prior, () => block);
  const legacyReader = prior.replace('(record !== null && (record.id !== id || typeof record.revision !== "string"))',
    "(record && record.id !== id)");
  for (const reader of [prior, legacyReader]) {
    const legacy = reader.replace("read: (id: string) => this.readRecord(id)", "read: (id: string) => this.readCommitted(id)");
    if (current.split(legacy).length === 2) return current.replace(legacy, () => block);
  }
  return current;
}

function legacyColumnSections(baseline, fields) {
  // Recover the exact generated widths from the contract. An integer and a decimal have identical column markup.
  const widths = { string: 180, decimal: 144, int: 120, bool: 104 };
  const byKey = new Map(fields.map(field => [strings.camelize(field.name), widths[field.type]]));
  const sized = baseline.replace(/this\.labels\.fields\.(\w+)/g, (title, key) => `${title}, width: ${byKey.get(key)}`);
  const plain = sized.replaceAll(', type: "yn"', "")
    .replace(/, format: row => row\.(\w+) == null \? "" : row\.\1 \? this\.labels\.yes : this\.labels\.no/g, "");
  return [sized, plain, plain.replace(/, width: \d+(?:, fixed: "left")?, index:/g, ", index:")];
}

function extend(tree, file, baseline, next, fields) {
  check(tree.exists(file), `Missing generated source: ${file}`);
  const original = tree.readText(file);
  let current = original.replaceAll("\r\n", "\n");
  // Upgrade only the two generated selection sets. Preserve custom fields outside these exact anchors.
  if (file.endsWith("/operations.gql")) {
    const brief = baseline.match(/^fragment \w+Brief on \w+ \{\n  id\n  revision\n  # <geex:brief>/)?.[0];
    const detail = baseline.match(/^fragment \w+Detail on \w+ \{\n  \.\.\.\w+Brief\n/m)?.[0];
    if (brief && detail) {
      const oldBrief = brief.replace("  revision\n", "");
      const oldDetail = detail + "  revision\n";
      if (current.split(oldBrief).length === 2 && current.split(oldDetail).length === 2)
        current = current.replace(oldBrief, brief).replace(oldDetail, detail);
    }
  }
  const replacements = sections(next);
  for (const [name, before] of sections(baseline)) {
    const after = replacements.get(name);
    if (name === "reviewLabels") current = upgradeReview(current, baseline, before);
    if (name === "recordName" && !current.includes("geex:recordName>")) {
      // Earlier editors used a single unmarked field. Only adopt the exact generated assignment in its original context.
      const title = before.split("\n")[1].replace("item.name || item.title", "item.name");
      const assignment = current.includes("    if (item && form) this.rememberSaved(item);\n    else this.entity = item;")
        ? "    else this.entity = item;" : "    this.entity = item;";
      const context = line => `${assignment}\n${line}\n`;
      const anchor = context(title);
      const following = current.split(anchor);
      if (following.length === 2 && /^    (?:this\.bindForm\(this\.fb\.build\(\{|const controls = \{)\n/.test(following[1]))
        current = current.replace(anchor, () => context(after));
      continue;
    }
    if (before === after) continue;
    if (!current.includes(before)) {
      let legacy = before;
      if ((name === "create" || name === "edit") && file.endsWith(".cs"))
        legacy = before.replaceAll("global::Geex.BusinessException(global::Geex.GeexExceptionType.", "BusinessException(GeexExceptionType.");
      if (name === "params" && file.endsWith("/list.page.ts"))
        legacy = before.replaceAll(', type: "string"', "");
      if (name === "columns" && file.endsWith("/list.page.ts"))
        legacy = legacyColumnSections(before, fields).find(section => current.includes(section)) ?? before;
      if (legacy !== before && current.split(legacy).length === 2) current = current.replace(legacy, () => before);
    }
    check(after && current.split(before).length === 2 && current.split(`<geex:${name}>`).length === 2,
      `Local changes or missing anchor in ${file} <geex:${name}>. Reconcile before adding fields.`);
    current = current.replace(before, () => after);
  }
  const result = original.includes("\r\n") ? current.replaceAll("\n", "\r\n") : current;
  if (result !== original) tree.overwrite(file, result);
}

function register(tree, context, spec) {
  const { project, module } = spec;
  const host = `server/${project}.Core`;
  const csproj = `${host}/${project}.Core.csproj`;
  const startup = `${host}/Core.Module.cs`;
  const registryPath = `${client}/module-registry.ts`;
  for (const file of [csproj, startup, registryPath]) check(tree.exists(file), `Missing Geex host: ${file}`);
  const projectFile = tree.readText(csproj);
  const moduleFile = tree.readText(startup);
  const moduleName = `${project}.${module}`;
  const route = strings.dasherize(module);
  check(!projectFile.includes(`${moduleName}.Core.csproj`) && !moduleFile.includes(`${moduleName}.Core.${module}Module`) &&
    !tree.getDir(`${client}/${route}`).subfiles.length && !tree.readText(registryPath).includes(`"./${route}"`),
    `Module ${module} already registered.`);
  check(projectFile.split("</Project>").length === 2 && moduleFile.split("[DependsOn(").length === 2, "Expected one Core module and project.");
  const nl = projectFile.includes("\r\n") ? "\r\n" : "\n";
  const reference = `..\\modules\\${moduleName}\\${moduleName}.Core\\${moduleName}.Core.csproj`;
  tree.overwrite(csproj, projectFile.replace("</Project>",
    `  <ItemGroup>${nl}    <ProjectReference Include="${reference}" />${nl}  </ItemGroup>${nl}</Project>`));
  tree.overwrite(startup, moduleFile.replace("[DependsOn(",
    `[DependsOn(${moduleFile.includes("\r\n") ? "\r\n" : "\n"}        typeof(global::${moduleName}.Core.${module}Module),`));
  updateRegistry(tree, { name: route, registryPath, menuGroup: "Common.menu.systemModules" }, context);
}

exports.validate = validate;
exports.render = render;
exports.generate = ({ contract, schema }) => async (tree, context) => {
  check(typeof contract === "string" && /^[\w./-]+\.json$/.test(contract) && !contract.startsWith("/") &&
    !contract.split("/").includes(".."), "Pass a project-relative contract.json.");
  const spec = JSON.parse(tree.readText(contract));
  const owners = new Map();
  validate(spec, owners);
  checkHostNames(file => tree.exists(file) && tree.readText(file), client, spec.module);
  const folder = ".geex/business";
  const state = `${folder}/${strings.dasherize(spec.module)}.json`;
  check(normalize(contract) !== state, "Use a separate input contract.");
  for (const file of tree.getDir(folder).subfiles) {
    const sibling = folder + "/" + file;
    if (file.endsWith(".json") && sibling !== state) validate(JSON.parse(tree.readText(sibling)), owners);
  }
  const references = frameworkReferences(tree.readText(`server/${spec.project}.Core/${spec.project}.Core.csproj`));
  const files = render(spec, references);
  const fragments = checkHostDocuments(tree, spec, files);
  let baseline, previous;
  if (tree.exists(state)) {
    previous = JSON.parse(tree.readText(state));
    validate(previous);
    check(isDeepStrictEqual(previous, { ...spec, fields: spec.fields.slice(0, previous.fields.length) }),
      "Only append new fields. Migrate existing contracts and data explicitly.");
    for (const file of Object.keys(files)) check(tree.exists(file), `Missing generated source: ${file}`);
    checkServerRegistration(spec, process.cwd(), file => tree.readText(file));
    baseline = render(previous, references);
  }
  const operations = `${client}/${strings.dasherize(spec.module)}/graphql/operations.gql`;
  await checkHostSchema(tree, previous ?? spec, contract, schema, baseline?.[operations], operations, fragments);
  const draft = tree.branch();
  if (baseline) {
    if (isDeepStrictEqual(baseline, files)) return tree;
    for (const [file, source] of Object.entries(files)) extend(draft, file, baseline[file], source, spec.fields);
    draft.overwrite(state, JSON.stringify(spec, null, 2) + "\n");
  } else {
    for (const file of Object.keys(files)) check(!tree.exists(file), `File already exists: ${file}`);
    register(draft, context, spec);
    for (const [file, source] of Object.entries(files)) draft.create(file, source);
    draft.create(state, JSON.stringify(spec, null, 2) + "\n");
  }
  return draft;
};
