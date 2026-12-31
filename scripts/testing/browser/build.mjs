import { build } from "esbuild";
import { copyFileSync, existsSync, mkdirSync, readFileSync, realpathSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { createRequire } from "node:module";
import { pathToFileURL } from "node:url";

const root = import.meta.dirname;
const libs = resolve(root, "../../../frontend_libs");
const modules = resolve(process.env.GEEX_BROWSER_MODULES ?? join(libs, "geex-angular/node_modules"));
const gqlRedirect = createRequire(import.meta.url)(join(libs, "geex-angular/src/esbuild/gql-redirect.plugin.js"));
const zorroModules = dirname(realpathSync(join(modules, "ng-zorro-antd")));
const angular = createRequire(join(dirname(modules), "package.json"));
const ts = angular("typescript");
const { angularJitApplicationTransform } = await import(pathToFileURL(angular.resolve("@angular/compiler-cli")));
const outdir = resolve(process.env.GEEX_BROWSER_OUTPUT);
if (existsSync(outdir)) throw new Error("Choose a new GEEX_BROWSER_OUTPUT for each build.");
mkdirSync(outdir, { recursive: true });

function entry(name) {
  const dir = process.env.GEEX_BROWSER_PACKAGES
    ? resolve(process.env.GEEX_BROWSER_PACKAGES, name)
    : join(libs, name, "dist");
  const pkg = JSON.parse(readFileSync(join(dir, "package.json")));
  if (pkg.name !== "@geexcode/" + name) throw new Error("Unexpected package for " + name);
  return realpathSync(join(dir, pkg.exports["."].default));
}

// Signal queries such as viewChild.required need Angular's JIT transform before esbuild.
function compileTemplate(path) {
  const content = readFileSync(path, "utf8")
    .replace(/templateUrl:\s*"(.+?)"/g, (_, file) => "template: " + JSON.stringify(readFileSync(resolve(dirname(path), file), "utf8")))
    .replace(/styleUrl:\s*"(.+?)"/g, (_, file) => "styles: [" + JSON.stringify(readFileSync(resolve(dirname(path), file), "utf8")) + "]")
    .replace(/styleUrls:\s*\[".+?"\],/g, "");
  const options = {
    noLib: true, noResolve: true, target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ESNext,
    experimentalDecorators: true, useDefineForClassFields: false,
  };
  const host = ts.createCompilerHost(options);
  host.readFile = file => resolve(file) === path ? content : undefined;
  const program = ts.createProgram([path], options, host);
  const errors = program.getSyntacticDiagnostics();
  if (errors.length) throw new Error(ts.formatDiagnostics(errors, host));
  let contents;
  program.emit(undefined, (_, js) => { contents = js; }, undefined, false, {
    before: [angularJitApplicationTransform(program)],
  });
  if (!contents) throw new Error("No JavaScript produced for " + path);
  return { loader: "js", contents };
}

const result = await build({
  absWorkingDir: root,
  entryPoints: ["app.ts"],
  outdir,
  bundle: true,
  format: "esm",
  metafile: true,
  define: { ngDevMode: "false" },
  nodePaths: [modules, zorroModules],
  alias: {
    "@delon/theme/default.min.css": join(modules, "@delon/theme/default.min.css"),
  },
  tsconfig: join(root, "tsconfig.json"),
  plugins: [{
    name: "geex-browser",
    setup(builder) {
      builder.onResolve({ filter: /^@\/gql$/ }, () => ({ path: "/enums.js", external: true }));
      builder.onResolve({ filter: /\/shared\/graphql\/(fragments|queries)\.gql$/ }, () => ({ path: join(root, "fragments.ts") }));
      builder.onResolve({ filter: /^@geexcode\/geex-[\w-]+$/ }, ({ path }) => ({ path: entry(path.split("/")[1]) }));
      builder.onLoad({ filter: /\.(page|component|directive|widget)\.ts$/ }, ({ path }) => compileTemplate(path));
    },
  }, gqlRedirect({ tsconfigPath: join(root, "tsconfig.json") })],
});
copyFileSync(join(root, "index.html"), join(outdir, "index.html"));
writeFileSync(join(outdir, "bundle.json"), JSON.stringify(result.metafile, null, 2));
