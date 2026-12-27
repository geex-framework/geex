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

function syncModule(options) {
  return (tree, context) => {
    const manifest = readManifest(tree);
    const moduleNames = options.all
      ? Object.keys(manifest.modules || {})
      : options.name
        ? [strings.dasherize(options.name)]
        : [];

    if (moduleNames.length === 0) {
      throw new SchematicsException("Option 'name' is required, or pass --all to sync every recorded module.");
    }

    return chain(moduleNames.map(name => syncOneModule(options, name)))(tree, context);
  };
}

exports.syncModule = syncModule;
