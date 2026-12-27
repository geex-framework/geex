const { posix } = require("node:path");
const ts = require("typescript");
const { strings } = require("@angular-devkit/core");
const { ensureExtensionDependencies } = require("../extension-dependencies");
const { checkHostNames } = require("../host-names");
const {
  chain,
  MergeStrategy,
  mergeWith,
  SchematicsException,
} = require("@angular-devkit/schematics");
const {
  isBindingName,
  moduleDefinition,
  packageVersion,
  readManifest,
  writeManifest,
  templateSource,
  toCamelAlias,
} = require("../template-utils");

function updateRegistry(tree, options, context) {
  const registryPath = options.registryPath ?? "src/app/modules/module-registry.ts";
  const definition = options.definition ?? moduleDefinition(options.name);
  checkHostNames(file => tree.exists(file) && tree.readText(file), posix.dirname(registryPath), definition);
  if (!tree.exists(registryPath)) {
    context.logger.warn(`Skip registry update: ${registryPath} not found`);
    return;
  }

  const source = tree.readText(registryPath);
  const updated = registeredSource(source, { ...options, definition }, registryPath);
  if (updated !== source) tree.overwrite(registryPath, updated);
}

function registeredSource(source, options, registryPath = "src/app/modules/module-registry.ts") {
  const file = ts.createSourceFile(registryPath, source, ts.ScriptTarget.Latest, true);
  const name = strings.dasherize(options.name);
  const definition = options.definition ?? moduleDefinition(name, options.template);
  const relative = options.targetPath
    ? posix.relative(posix.dirname(registryPath), options.targetPath.replaceAll("\\", "/"))
    : name;
  const moduleImport = relative.startsWith("../") ? relative : "./" + relative;
  const routesImport = moduleImport + "/" + definition.entry + ".routes";
  const loader = `() => import(${JSON.stringify(routesImport)}).then(m => m.${definition.routesExport})`;
  const imports = file.statements.filter(ts.isImportDeclaration);
  const existing = imports.find(node => node.moduleSpecifier.text === moduleImport);
  const alias = existing?.importClause?.namedBindings?.name?.text ?? toCamelAlias(name);
  const edits = [];
  const newline = source.includes("\r\n") ? "\r\n" : "\n";

  function invalid(anchor) {
    throw new SchematicsException(`Cannot register '${name}' in ${registryPath}. Check ${anchor}.`);
  }
  function initializer(key) {
    const value = file.statements.filter(ts.isVariableStatement)
      .flatMap(statement => [...statement.declarationList.declarations])
      .find(declaration => declaration.name.getText(file) === key)?.initializer;
    return value && ts.isAsExpression(value) ? value.expression : value;
  }
  function property(object, key) {
    const matches = object?.properties?.filter(p => p.name?.text === key);
    if (matches?.length > 1) invalid("duplicate " + key);
    return matches?.[0];
  }
  function append(node, entry, anchor) {
    const items = node?.properties ?? node?.elements;
    if (!items) invalid(anchor);
    const closing = node.getEnd() - 1;
    const indent = source.slice(source.lastIndexOf("\n", closing) + 1, closing);
    const multiline = /^\s*$/.test(indent);
    if (items.length && !items.hasTrailingComma) edits.push([items.end, ","]);
    edits.push([closing, multiline ? `  ${entry},${newline}${indent}` : ` ${entry},`]);
  }

  const functions = file.statements.filter(ts.isFunctionDeclaration);
  const factory = functions.find(node => node.name?.text === "pickModuleI18n");
  if (!isBindingName(alias) || (existing && !existing.importClause?.namedBindings?.name)) {
    invalid("namespace import " + alias);
  }
  if (initializer(alias) || functions.some(node => node.name?.text === alias) ||
      factory?.parameters.some(p => p.name.getText(file) === alias)) {
    invalid("conflicting binding " + alias);
  }
  if (!existing) {
    if (imports.some(({ importClause: clause }) => clause?.name?.text === alias ||
      clause?.namedBindings?.name?.text === alias || clause?.namedBindings?.elements?.some(x => x.name.text === alias))) {
      invalid("namespace import " + alias + " from " + moduleImport);
    }
    const pos = imports.at(-1)?.end ?? 0;
    edits.push([pos, `${pos ? newline : ""}import * as ${alias} from ${JSON.stringify(moduleImport)};${pos ? "" : newline}`]);
  }

  const modules = initializer("installedModules");
  const installed = property(modules, alias);
  if (!installed) append(modules, alias, "installedModules");
  else if (!ts.isShorthandPropertyAssignment(installed) && installed.initializer?.getText(file) !== alias) {
    invalid("installedModules." + alias);
  }
  function checkLoader(loader, anchor) {
    const then = loader?.body;
    const call = then?.expression?.expression;
    const pick = then?.arguments?.[0];
    if (then?.expression?.name?.text !== "then" || call?.expression?.kind !== ts.SyntaxKind.ImportKeyword ||
        call.arguments[0]?.text !== routesImport ||
        !pick?.parameters?.length || pick.body?.expression?.text !== pick.parameters[0].name.text ||
        pick.body?.name?.text !== definition.routesExport) invalid(anchor + ".loadChildren");
  }
  if (definition.registration === "login") {
    const key = "authenticationLoadChildren";
    const declarations = file.statements.filter(ts.isVariableStatement)
      .filter(statement => statement.declarationList.declarations.some(node => node.name.getText(file) === key));
    if (alias === key || functions.some(node => node.name?.text === key) || declarations.length > 1 ||
        imports.some(({ importClause: clause }) => clause?.name?.text === key ||
          clause?.namedBindings?.name?.text === key || clause?.namedBindings?.elements?.some(x => x.name.text === key))) invalid(key);
    if (declarations.length) {
      if (!declarations[0].modifiers?.some(modifier => modifier.kind === ts.SyntaxKind.ExportKeyword)) invalid("export " + key);
      checkLoader(initializer(key), key);
    } else {
      edits.push([source.length, `${newline}export const ${key} = ${loader};${newline}`]);
    }
  }
  if (definition.registration === "menu") {
    const routes = initializer("authenticatedModuleChildren");
    const matching = routes?.elements?.filter(route => property(route, "path")?.initializer?.text === definition.entry);
    if (matching?.length > 1) invalid("duplicate route " + definition.entry);
    if (matching?.length) {
      checkLoader(property(matching[0], "loadChildren")?.initializer, "authenticatedModuleChildren");
    } else {
      append(routes, `{ path: "${definition.entry}", loadChildren: ${loader} }`, "authenticatedModuleChildren");
    }
    const menus = initializer("defaultMenus")?.elements ?? [];
    const children = group => property(group, "children")?.initializer;
    const contributes = (array, id) => array?.elements?.some(element =>
      ts.isSpreadElement(element) && element.expression.name?.text === "menuContribution" &&
      element.expression.expression?.text === id);
    if (!menus.some(menu => contributes(children(menu), alias))) {
      const group = menus.find(menu => property(menu, "i18n")?.initializer?.text === (options.menuGroup ?? "Common.menu.systemConfig"))
        ?? menus.find(menu => contributes(children(menu), "identity"));
      append(children(group), `...${alias}.menuContribution`, "defaultMenus / Common.menu.systemConfig.children");
    }
  }

  const key = definition.localeKey;
  const addLocale = (object, locale, anchor) => {
    const entry = property(object, key);
    if (!entry) append(object, `${key}: ${alias}.i18n[${locale}]`, anchor);
    else {
      const lookup = entry.initializer;
      if (lookup?.expression?.expression?.text !== alias || lookup.expression.name?.text !== "i18n" ||
          lookup.argumentExpression?.text !== locale.replace(/"/g, "")) invalid(anchor + "." + key);
    }
  };
  if (factory) {
    addLocale(factory.body?.statements.find(ts.isReturnStatement)?.expression, factory.parameters[0]?.name.getText(file), "pickModuleI18n");
  } else {
    addLocale(initializer("moduleI18nZhCN"), '"zh-CN"', "moduleI18nZhCN");
    addLocale(initializer("moduleI18nEnUS"), '"en-US"', "moduleI18nEnUS");
  }

  // Apply offsets in reverse, retaining the host's comments and formatting.
  let updated = source;
  for (const [position, text] of edits.reverse().sort(([a], [b]) => b - a)) {
    updated = updated.slice(0, position) + text + updated.slice(position);
  }
  return updated;
}

function addModule(options) {
  return (tree, context) => {
    if (!options.name) {
      throw new SchematicsException("Option 'name' is required.");
    }
    const name = strings.dasherize(options.name);
    const targetPath = posix.join(options.path.replaceAll("\\", "/"), name);
    const shouldOverwrite = options.force || options.overwrite;
    if (tree.exists(`${targetPath}/index.ts`) && !shouldOverwrite) {
      throw new SchematicsException(
        `Module already exists at ${targetPath}. Use --force to overwrite (destructive).`,
      );
    }

    const manifest = readManifest(tree, false);
    manifest.modules ??= {};
    const definition = moduleDefinition(name, options.template ?? manifest.modules[name]?.template, tree.exists(`${targetPath}/${name}.routes.ts`));
    const selectedTemplate = definition.template;
    const mergeStrategy = shouldOverwrite ? MergeStrategy.Overwrite : MergeStrategy.Default;
    return chain([
      t => { updateRegistry(t, { ...options, name, targetPath, definition }, context); return t; },
      mergeWith(templateSource({ modules: manifest.modules, template: selectedTemplate, options, name, targetPath }), mergeStrategy),
      t => {
        ensureExtensionDependencies(t, definition);
        manifest.modules[name] = {
          path: targetPath, template: selectedTemplate, templateVersion: packageVersion, installedAt: new Date().toISOString(),
        };
        writeManifest(t, manifest);
        return t;
      },
    ])(tree.branch(), context);
  };
}

exports.registeredSource = registeredSource;
exports.updateRegistry = updateRegistry;
exports.addModule = addModule;
exports.toCamelAlias = toCamelAlias;
