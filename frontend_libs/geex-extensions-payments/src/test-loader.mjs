import { readFileSync } from "node:fs";
import ts from "typescript";

const page = readFileSync(new URL("../../geex-angular/src/delon/base/list-page.ts", import.meta.url), "utf8");
const api = ts.transpileModule(page, { compilerOptions: { module: ts.ModuleKind.ESNext } }).outputText;

export async function resolve(specifier, context, nextResolve) {
  if (specifier === "@geexcode/geex-angular") {
    return { url: `data:text/javascript,${encodeURIComponent(api)}export const provideGeexModuleContribution = value => value;`, shortCircuit: true };
  }
  return nextResolve(specifier, context);
}
