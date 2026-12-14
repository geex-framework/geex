import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("provideGeexAuditLogs", () => {
  it("uses the list ID variable and binds it to the audit request", () => {
    const query = fs.readFileSync(path.join(__dirname, "graphql.ts"), "utf8");
    assert.match(query, /mutation deleteAuditLogs\(\$ids: \[String!\]!\)/);
    assert.match(query, /deleteAuditLogs\(request: \{ ids: \$ids \}\)/);
    const service = fs.readFileSync(path.join(__dirname, "audit-logs.module.ts"), "utf8");
    assert.match(service, /variables: \{ ids \}/);
  });

  it("registers auditLogs through core module contributions", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-audit-logs.ts"), "utf8");
    assert.match(source, /GEEX_AUDIT_LOGS_OPTIONS/);
    assert.match(source, /auditLogs:/);
    assert.match(source, /provideGeexModuleContribution/);
  });

  it("exposes loadAuditLogs and deleteAuditLogs helpers", () => {
    const moduleSource = fs.readFileSync(path.join(__dirname, "audit-logs.module.ts"), "utf8");
    assert.match(moduleSource, /loadAuditLogs/);
    assert.match(moduleSource, /deleteAuditLogs/);
  });
});
