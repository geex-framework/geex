import { describe, it } from "node:test";
import vm from "node:vm";
import ts from "typescript";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
const __dirname = path.dirname(fileURLToPath(import.meta.url));
describe("provideGeexIdentity", () => {
  it("registers the identity module through core module contributions and consumes multiTenant/authentication from the modules bag", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-identity.ts"), "utf8");
    assert.match(source, /GEEX_IDENTITY_OPTIONS/);
    assert.match(source, /provideGeexModuleContribution/);
    assert.match(source, /modules\["multiTenant"\]/);
    assert.match(source, /modules\["authentication"\]/);
    assert.match(source, /provideGeexMultiTenant.*provideGeexAuthentication/);
    assert.match(source, /return \{ identity \}/);
    assert.match(source, /provideGeexApolloTypePolicies/);
    assert.match(source, /User:\s*\{/);
    assert.match(source, /Org:\s*\{/);
    assert.match(source, /EnvironmentProviders/);
    assert.match(source, /makeEnvironmentProviders/);
  });
  it("keeps same-code organizations distinct and preserves the server membership list", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-identity.ts"), "utf8");
    const { outputText } = ts.transpileModule(source, {
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
    });
    const exports = {};
    vm.runInNewContext(outputText, { exports, require: () => ({ InjectionToken: class {} }) });
    const { Org, User } = exports.geexIdentityTypePolicies();
    const key = org => Org.keyFields(org).map(field => org[field]).join(":");
    assert.notEqual(key({ id: "a", code: "root" }), key({ id: "b", code: "root" }));
    assert.equal(Org.keyFields({ code: "root" }), false);
    assert.equal(User.fields?.orgs?.read, undefined);
  });
  it("offers tenant permissions only to a host with the module enabled", () => {
    const source = fs.readFileSync(path.join(__dirname, "tokens/permission.tokens.ts"), "utf8");
    const { outputText } = ts.transpileModule(source, {
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
    });
    const exports = {}, geex = {};
    vm.runInNewContext(outputText, { exports, require: () => ({ InjectionToken: class {}, geex }) });
    const filter = exports.defaultGeexPermissionFilter;
    const ordinary = ["identity_query_users", "settings_mutation_editSetting", "multiTenantReports_query_totals"];
    const permissions = [...ordinary, "multiTenant_query_tenants", "multiTenant_mutation_editTenant"];
    assert.deepEqual(filter(permissions), ordinary);
    geex.multiTenant = { enabled: () => false, current: () => assert.fail("no tenant resolution needed") };
    assert.deepEqual(filter(permissions), ordinary);
    geex.multiTenant = { enabled: () => true, current: () => ({ code: "east" }) };
    assert.deepEqual(filter(permissions), ordinary);
    geex.multiTenant.current = () => null;
    assert.deepEqual(filter(permissions), permissions);
  });

  it("no longer owns tenant/auth module creation", () => {
    assert.equal(fs.existsSync(path.join(__dirname, "tenant.module.ts")), false);
    assert.equal(fs.existsSync(path.join(__dirname, "auth.module.ts")), false);
  });
  it("uses core-owned GeexModule contracts", () => {
    const moduleContract = fs.readFileSync(path.join(__dirname, "geex-module.ts"), "utf8");
    assert.match(moduleContract, /from "@geexcode\/geex-angular"/);
    assert.doesNotMatch(moduleContract, /type GeexModule.*=\s*\{/s);
  });
  it("exposes tenant types and a precise login projection", () => {
    const types = fs.readFileSync(path.join(__dirname, "types.ts"), "utf8");
    assert.match(types, /from "@geexcode\/geex-extensions-multi-tenant"/);
    assert.doesNotMatch(types, /loginProvider:|\[key: string\]: any/);
    assert.match(types, /allParentOrgs: OrgSummary\[\]/);
  });
});
