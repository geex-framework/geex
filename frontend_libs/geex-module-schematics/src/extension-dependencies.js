const { packageVersion } = require("./template-utils");

const related = {
  "approval-flows": ["authentication", "favorites", "messaging"],
  authentication: ["authentication-wechat", "captcha", "identity", "multi-tenant"],
  backups: ["messaging"],
  identity: ["authentication", "favorites", "messaging"],
  messaging: ["authentication"],
  settings: ["multi-tenant"],
};

function ensureExtensionDependencies(tree, template) {
  if (template === "blank" || !tree.exists("package.json")) return;
  const manifest = JSON.parse(tree.read("package.json").toString("utf8"));
  const sections = ["dependencies", "devDependencies", "optionalDependencies", "peerDependencies"];
  const version = manifest.dependencies?.["@geexcode/geex-angular"] ?? packageVersion;
  let changed = false;
  for (const name of [template, ...(related[template] ?? [])]) {
    const dependency = "@geexcode/geex-extensions-" + name;
    if (sections.some(section => Object.hasOwn(manifest[section] ?? {}, dependency))) continue;
    manifest.dependencies ??= {};
    manifest.dependencies[dependency] = version;
    changed = true;
  }
  if (changed) tree.overwrite("package.json", JSON.stringify(manifest, null, 2) + "\n");
}
exports.ensureExtensionDependencies = ensureExtensionDependencies;
