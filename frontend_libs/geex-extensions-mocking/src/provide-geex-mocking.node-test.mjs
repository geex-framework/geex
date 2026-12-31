import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { buildSchema, parse, validate } from "graphql";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("provideGeexMocking", () => {
  it("reads the reviewed revision for both management lists", () => {
    const source = fs.readFileSync(path.join(__dirname, "graphql.ts"), "utf8");
    const operations = [...source.matchAll(/gql`([^`]+)`/g)].map(([, text]) => parse(text));
    const schema = process.env.GEEX_MOCKING_SCHEMA
      ? buildSchema(fs.readFileSync(process.env.GEEX_MOCKING_SCHEMA, "utf8"), { assumeValid: true })
      : undefined;
    for (const name of ["mockRules", "mockWechatProfiles"]) {
      const query = operations.find(op => op.definitions[0].name.value === name);
      const list = query.definitions[0].selectionSet.selections[0];
      assert.equal(list.name.value, name);
      assert.ok(list.selectionSet.selections.some(field => field.name.value === "revision"), name);
      if (schema) assert.deepEqual(validate(schema, query).map(error => error.message), []);
    }
  });

  it("requires the original version on all five reviewed mutations", { skip: !process.env.GEEX_MOCKING_SCHEMA }, () => {
    const schema = buildSchema(fs.readFileSync(process.env.GEEX_MOCKING_SCHEMA, "utf8"), { assumeValid: true });
    const mutations = schema.getMutationType().getFields();
    for (const name of ["editMockRule", "setMockRuleEnabled", "deleteMockRule", "editMockWechatProfile", "deleteMockWechatProfile"]) {
      const input = mutations[name].args.find(arg => arg.name === "request").type;
      assert.ok(String(input).endsWith("!"), name);
      for (const key of ["id", "revision"]) assert.equal(String(input.ofType.getFields()[key].type), "String!", name + "." + key);
    }
  });

  it("registers the mocking module through core module contributions", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-mocking.ts"), "utf8");
    assert.match(source, /GEEX_MOCKING_OPTIONS/);
    assert.match(source, /provideGeexModuleContribution/);
    assert.match(source, /\(\{\s*mocking:/);
    assert.match(source, /EnvironmentProviders/);
    assert.match(source, /makeEnvironmentProviders/);
  });

  it("uses core-owned GeexModule contracts", () => {
    const types = fs.readFileSync(path.join(__dirname, "mocking.types.ts"), "utf8");
    assert.match(types, /from "@geexcode\/geex-angular"/);
    assert.match(types, /declare module "@geexcode\/geex-angular"/);
    assert.match(types, /mocking:/);
  });

  it("registers menu contribution by default", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-mocking.ts"), "utf8");
    assert.match(source, /MockingMenuContribution/);
    assert.match(source, /GEEX_MENU_CONTRIBUTIONS/);
  });
});
