import fs from "node:fs";
import path from "node:path";
import { createRequire } from "node:module";
import { obsoleteFiles } from "./migrations.mjs";
import { Kind, parse } from "graphql";

const remote = source => typeof source === "string" && /^https?:\/\//.test(source);

export async function configuration(admin) {
  const require = createRequire(path.join(admin, "package.json"));
  const { loadCodegenConfig, generate, CodegenContext } = require("@graphql-codegen/cli");
  const { config } = await loadCodegenConfig({ configFilePath: path.join(admin, ".graphqlrc.yml") });
  const sources = [config.schema].flat();
  const endpoint = sources.find(remote);
  return { generate, CodegenContext, config, sources, endpoint };
}

export async function ready(endpoint) {
  if (!endpoint) return false;
  try {
    const response = await fetch(endpoint, {
      method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ query: "query GeexReady { __typename }" }),
      signal: AbortSignal.timeout(4000),
    });
    const result = await response.json();
    return response.ok && !result.errors?.length && !!result.data?.__typename;
  } catch {
    return false;
  }
}

function unownedFiles(admin, config, results, loaded, retired) {
  const owned = new Set(results.map(result => path.resolve(admin, result.filename)));
  const leftovers = new Set();
  for (const [folder, options] of Object.entries(config.generates ?? {})) {
    if (options.preset !== "near-operation-file") continue;
    const extension = options.presetConfig?.extension ?? ".generated.ts";
    const root = path.resolve(admin, folder);
    if (!fs.existsSync(root)) continue;
    function visit(dir) {
      for (const item of fs.readdirSync(dir, { withFileTypes: true })) {
        const file = path.join(dir, item.name);
        if (item.isDirectory() && !["node_modules", ".git"].includes(item.name)) visit(file);
        if (!item.isFile() || owned.has(file) || retired.has(file)) continue;
        const relative = path.relative(admin, file);
        if (/\.(gql|graphql)$/i.test(file) && !loaded.has(file)) {
          const text = fs.readFileSync(file, "utf8");
          if (!text.replace(/#.*/g, "").trim()) continue;
          const { definitions } = parse(text);
          if (definitions.some(def => def.kind === Kind.OPERATION_DEFINITION || def.kind === Kind.FRAGMENT_DEFINITION)) {
            leftovers.add(relative);
          }
        } else if (item.name.endsWith(extension) || /(?:^|\/)graphql\/\.generated\/.+\.ts$/.test(relative.replaceAll("\\", "/"))) {
          leftovers.add(relative);
        }
      }
    }
    visit(root);
  }
  return [...leftovers].sort();
}

// Codegen resolves presets, plugins and globs from the host working directory.
export async function checkGraphql(admin, schema, write, record, obsolete = []) {
  const retired = new Set(obsolete.map(x => x.file));
  const original = process.cwd();
  const override = schema && !remote(schema) ? path.resolve(original, schema) : schema;
  process.chdir(admin);
  try {
    const { generate, CodegenContext, config, sources, endpoint } = await configuration(admin);
    if (override && sources.filter(remote).length !== 1) {
      throw new Error("Expected one remote schema in .graphqlrc.yml for --schema");
    }
    const server = override || endpoint;
    if (remote(server) && !(await ready(server))) {
      record("graphql.endpoint", false, "GraphQL unavailable. Start the API or use --schema <file>");
      return;
    }
    if (override && !remote(override) && !fs.existsSync(override)) {
      record("graphql.schema", false, "Schema file not found. Check --schema");
      return;
    }
    const resolved = {
      ...config, silent: true, watch: false, hooks: {}, allowPartialOutputs: false,
      schema: sources.map(source => remote(source) && override ? override : source),
    };
    // Distinct input files can share the same generated filename. Track the paths loaded by Codegen.
    const loaded = new Set();
    class ProjectContext extends CodegenContext {
      async loadDocuments(pointer) {
        const documents = (await super.loadDocuments(pointer)).filter(doc =>
          !doc.location || !retired.has(path.resolve(admin, doc.location)));
        for (const doc of documents) {
          if (doc.location) loaded.add(path.resolve(admin, doc.location));
        }
        return documents;
      }
    }
    const results = await generate(new ProjectContext({ config: resolved }), false);
    if (!results.length) throw new Error("No generated files. Check .graphqlrc.yml generates and documents");
    const unowned = unownedFiles(admin, config, results, loaded, retired);
    if (unowned.length) {
      record("graphql.unowned", false, "Include operation sources in documents or remove obsolete files after reviewing their consumers: " + unowned.join(", "));
      return;
    }
    const normalize = text => text.replaceAll("\r\n", "\n");
    const differs = ({ filename, content }) =>
      !fs.existsSync(filename) || normalize(fs.readFileSync(filename, "utf8")) !== normalize(content);
    const changed = results.filter(differs);
    if (retired.size) {
      // Codegen may load plugins and wait for a remote API. Recheck sources and consumers before writing.
      if (!write || results.some(x => retired.has(path.resolve(admin, x.filename))) ||
          JSON.stringify(obsoleteFiles(admin)) !== JSON.stringify(obsolete)) {
        record("migration.conflict", false, "Migration inputs changed or a client still has an owner. Review and rerun geex check.");
        return;
      }
    }
    if (write && changed.length) {
      for (const { filename, content } of changed) {
        fs.mkdirSync(path.dirname(filename), { recursive: true });
        fs.writeFileSync(filename, content);
      }
    }
    const stale = write ? changed.filter(differs) : changed;
    if (!stale.length && retired.size) {
      for (const item of obsolete) {
        fs.unlinkSync(item.file);
        record("migration.removed", true, item.relative);
      }
    }
    record("graphql.generated", !stale.length, stale.length
      ? "Run geex check --write with the same schema. Changed files: " +
        stale.map(x => path.relative(admin, x.filename)).join(", ")
      : results.length + " generated files verified");
  } finally {
    process.chdir(original);
  }
}
