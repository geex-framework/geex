import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("provideGeexBackgroundJob", () => {
  it("registers backgroundJob through core module contributions", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-background-job.ts"), "utf8");
    assert.match(source, /backgroundJob:/);
    assert.match(source, /provideGeexModuleContribution/);
  });

  it("loads just the requested job history page separately from the list", () => {
    const gql = fs.readFileSync(path.join(__dirname, "graphql.ts"), "utf8");
    const [list, details] = gql.split("export const GQL_JOB_HISTORY");
    assert.doesNotMatch(list, /executionHistories/);
    assert.match(details, /id: \{ eq: \$id \}/);
    assert.match(details, /executionHistories\(skip: \$skip, take: \$take\)/);
    const moduleSource = fs.readFileSync(path.join(__dirname, "background-job.module.ts"), "utf8");
    assert.match(moduleSource, /loadJobStates/);
    assert.match(moduleSource, /loadJobHistory/);
  });
});
