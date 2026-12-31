const { packageVersion } = require("./template-utils");

const sections = ["dependencies", "devDependencies", "optionalDependencies", "peerDependencies"];

function missingDependencies(manifest, definition) {
  return definition.packages.filter(key => !sections.some(section => Object.hasOwn(manifest[section] ?? {}, key)));
}

function ensureExtensionDependencies(tree, definition) {
  if (!definition.packages.length || !tree.exists("package.json")) return;
  const manifest = JSON.parse(tree.read("package.json").toString("utf8"));
  const version = manifest.dependencies?.["@geexcode/geex-angular"] ?? packageVersion;
  let changed = false;
  for (const dependency of missingDependencies(manifest, definition)) {
    manifest.dependencies ??= {};
    manifest.dependencies[dependency] = version;
    changed = true;
  }
  if (changed) tree.overwrite("package.json", JSON.stringify(manifest, null, 2) + "\n");
}
exports.ensureExtensionDependencies = ensureExtensionDependencies;
exports.missingDependencies = missingDependencies;
