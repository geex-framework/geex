import fs from "node:fs";
import path from "node:path";
import { createRequire } from "node:module";

const remote = source => typeof source === "string" && /^https?:\/\//.test(source);

export async function configuration(admin) {
  const require = createRequire(path.join(admin, "package.json"));
  const { loadCodegenConfig, generate } = require("@graphql-codegen/cli");
  const { config } = await loadCodegenConfig({ configFilePath: path.join(admin, ".graphqlrc.yml") });
  const sources = [config.schema].flat();
  const endpoint = sources.find(remote);
  return { generate, config, sources, endpoint };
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

// Codegen resolves presets, plugins and globs from the host working directory.
export async function checkGraphql(admin, schema, write, record) {
  const original = process.cwd();
  const override = schema && !remote(schema) ? path.resolve(original, schema) : schema;
  process.chdir(admin);
  try {
    const { generate, config, sources, endpoint } = await configuration(admin);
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
    const results = await generate({
      ...config, silent: true, watch: false, hooks: {}, allowPartialOutputs: false,
      schema: sources.map(source => remote(source) && override ? override : source),
    }, write);
    const normalize = text => text.replaceAll("\r\n", "\n");
    const changed = results.filter(({ filename, content }) =>
      !fs.existsSync(filename) || normalize(fs.readFileSync(filename, "utf8")) !== normalize(content));
    if (!results.length) throw new Error("No generated files. Check .graphqlrc.yml generates and documents");
    record("graphql.generated", !changed.length, changed.length
      ? "Run geex check --write with the same schema. Changed files: " +
        changed.map(x => path.relative(admin, x.filename)).join(", ")
      : results.length + " generated files verified");
  } finally {
    process.chdir(original);
  }
}
