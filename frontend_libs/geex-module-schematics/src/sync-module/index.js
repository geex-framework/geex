const { strings } = require("@angular-devkit/core");
const { ensureExtensionDependencies } = require("../extension-dependencies");
const { updateRegistry } = require("../add-module");
const {
  chain,
  MergeStrategy,
  mergeWith,
  SchematicsException,
} = require("@angular-devkit/schematics");
const { packageVersion, isInstalledTemplate, moduleDefinition, readManifest, writeManifest, templateSource } = require("../template-utils");

function resolveTargetPath(manifestEntry, name, options) {
  if (manifestEntry?.path) {
    return manifestEntry.path.replace(/\\/g, "/");
  }
  return `${options.path}/${name}`;
}

function syncOneModule(options, name) {
  return (tree, context) => {
    const manifest = readManifest(tree);
    const manifestEntry = manifest.modules?.[name];
    if (!manifestEntry) {
      throw new SchematicsException(`Module '${name}' is not recorded in .geex/modules.json.`);
    }

    const targetPath = resolveTargetPath(manifestEntry, name, options);
    if (!tree.exists(`${targetPath}/index.ts`)) {
      throw new SchematicsException(`Module not found at ${targetPath}. Run add-module first.`);
    }

    const selectedTemplate = manifestEntry.template;
    if (!isInstalledTemplate(selectedTemplate)) {
      throw new SchematicsException(
        `Unknown template '${selectedTemplate}' for '${name}' in .geex/modules.json. Set the template to its installed extension name or 'blank'.`,
      );
    }
    const shouldOverwrite = options.force || options.overwrite;
    const definition = moduleDefinition(name, selectedTemplate, tree.exists(`${targetPath}/${name}.routes.ts`));
    const shouldInclude = filePath => {
      const normalized = String(filePath).replace(/^\//, "");
      if (!shouldOverwrite && (tree.exists(filePath) || tree.exists(normalized))) {
        context.logger.info(`skip existing ${filePath}`);
        return false;
      }
      return true;
    };
    const mergeStrategy = shouldOverwrite ? MergeStrategy.Overwrite : MergeStrategy.Default;
    const rules = [mergeWith(
      templateSource({ modules: manifest.modules, template: selectedTemplate, options, name, targetPath, shouldInclude }),
      mergeStrategy,
    )];
    rules.push(t => {
      updateRegistry(t, { ...options, name, targetPath, definition }, context);
      ensureExtensionDependencies(t, definition);
      manifest.modules[name] = {
        ...manifestEntry,
        path: targetPath,
        templateVersion: packageVersion,
        syncedAt: new Date().toISOString(),
      };
      writeManifest(t, manifest);
      return t;
    });

    return chain(rules)(tree.branch(), context);
  };
}

function syncTargets({ name, positional, all }, modules) {
  // DevKit supplies [] for a bare CLI call. Direct schematic calls must opt into --all.
  const target = name ?? positional?.[0];
  if (target !== undefined) {
    if (!target.trim() || all || (name !== undefined && positional?.length)) {
      throw new SchematicsException("Specify one non-empty module name or --all.");
    }
    return [strings.dasherize(target)];
  }
  const syncAll = all ?? positional?.length === 0;
  if (!syncAll) {
    throw new SchematicsException("Option 'name' is required, or pass --all to sync every recorded module.");
  }
  return Object.keys(modules ?? {});
}

function syncModule(options) {
  return (tree, context) => {
    const manifest = readManifest(tree);
    const moduleNames = syncTargets(options, manifest.modules);

    if (moduleNames.length === 0) {
      throw new SchematicsException("No modules recorded in .geex/modules.json. Run add-module first.");
    }

    return chain(moduleNames.map(name => syncOneModule(options, name)))(tree, context);
  };
}

exports.syncModule = syncModule;
