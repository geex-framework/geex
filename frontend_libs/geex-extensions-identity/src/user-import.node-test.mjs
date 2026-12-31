import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import fs from "node:fs";
import { createRequire } from "node:module";
import { it } from "node:test";
import vm from "node:vm";
import ts from "typescript";

const require = createRequire(import.meta.url);
const xlsx = createRequire(require.resolve("@geexcode/geex-angular/package.json"))("xlsx");
const digest = input => createHash("md5").update(input).digest("hex");
const exports = {};
const source = fs.readFileSync(new URL("./user-import.ts", import.meta.url), "utf8");
const { outputText } = ts.transpileModule(source, {
  compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
});
vm.runInNewContext(outputText, {
  exports, require: () => ({ loadXlsx: async () => xlsx, passwordDigest: digest }),
});
const { userImportHeaders, readUserImport } = exports;

function file(rows, name = "users.xlsx") {
  const book = xlsx.utils.book_new();
  xlsx.utils.book_append_sheet(book, xlsx.utils.aoa_to_sheet(rows), "Users");
  return { name, arrayBuffer: async () => xlsx.write(book, { type: "array", bookType: "xlsx" }) };
}

for (const language of ["zh-CN", "en-US"]) {
  it(`reads ${language} XLSX, preserving row numbers, leading zeros and exact passwords`, async () => {
    const rows = await readUserImport(file([
      userImportHeaders(language),
      [" 001 ", "  abc009  ", "", "", " a@b.cn ", "a, b", "r1，r2"],
      [],
      ["bob", ""],
    ]));
    assert.deepEqual(JSON.parse(JSON.stringify(rows)), [
      { rowNumber: 2, username: "001", password: digest("  abc009  "), nickname: null,
        phoneNumber: null, email: "a@b.cn", orgCodes: ["a", "b"], roleCodes: ["r1", "r2"] },
      { rowNumber: 4, username: "bob", password: "", nickname: null,
        phoneNumber: null, email: null, orgCodes: [], roleCodes: [] },
    ]);
  });
}

it("rejects unrelated worksheets and renamed text files", async () => {
  await assert.rejects(readUserImport(file([["id", "name"]])), /columns/);
  await assert.rejects(readUserImport(file([userImportHeaders("en-US")], "users.xls")), /XLSX/);
  await assert.rejects(readUserImport({ name: "users.xlsx", arrayBuffer: async () => new ArrayBuffer(8) }), /XLSX/);
});
