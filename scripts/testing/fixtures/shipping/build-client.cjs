const { build } = require("esbuild");
const { join } = require("node:path");
const redirect = require("@geexcode/geex-angular/esbuild/gql-redirect.plugin");

build({
  absWorkingDir: __dirname,
  entryPoints: ["operation-client.ts"],
  outfile: "output/operation-client.cjs",
  bundle: true,
  platform: "node",
  external: ["graphql", "graphql-tag"],
  plugins: [redirect({ tsconfigPath: join(__dirname, "tsconfig.json") })],
}).catch(() => { process.exitCode = 1; });
