import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const [, , stage, input] = process.argv;
assert.ok(["init", "append"].includes(stage) && input, "Usage: node setup.mjs <init|append> <server.graphql>");
const schema = path.resolve(input);
assert.ok(fs.statSync(schema).isFile(), "Expected a host SDL file.");
const cli = path.resolve(here, "../../../../frontend_libs/geex-module-schematics/bin/geex.mjs");
const server = "server/modules/GeexOrgGeex.Purchasing/GeexOrgGeex.Purchasing.Core";
const client = "client/admin/ClientApp/src/app/modules/purchasing";
const model = server + "/Entities/PurchaseOrder.cs";
const mutation = server + "/Gql/PurchaseOrder.Mutation.cs";
const orderRequests = server + "/Abstractions/Requests/OrderRequests.cs";
const initialLines = "public PurchaseLineInput[]? Lines";
const requiredLines = "public required PurchaseLineInput[] Lines";
const operations = client + "/graphql/operations.gql";
const actions = ["Submit", "Withdraw", "Approve", "Reject"];
const actionName = verb => verb[0].toLowerCase() + verb.slice(1) + "PurchaseOrder";
const read = file => fs.readFileSync(file, "utf8").replaceAll("\r\n", "\n");
const source = file => read(path.join(here, file));

function patch(file, before, after) {
  const original = read(file);
  assert.equal(original.split(before).length, 2, `Ambiguous anchor in ${file}: ${before}`);
  fs.writeFileSync(file, original.replace(before, () => after));
}

function generate(name) {
  const contract = `.geex/fixtures/${name}.json`;
  execFileSync(process.execPath, [cli, "generate", contract, "--schema", schema, "--dry-run=false"], { stdio: "inherit" });
}

assert.ok(fs.existsSync("server/GeexOrgGeex.Core/Core.Module.cs") && fs.existsSync(".geex-purchase-fixture"),
  "Run only in the isolated Geex template marked with .geex-purchase-fixture.");

if (stage === "init") {
  assert.ok(!fs.existsSync(server) && !fs.existsSync(client) && !fs.existsSync(".geex/fixtures"), "Use a fresh fixture.");
  fs.mkdirSync(".geex/fixtures", { recursive: true });
  for (const file of ["suppliers.json", "purchasing.json", "purchasing-note.json"]) {
    fs.copyFileSync(path.join(here, file), path.join(".geex/fixtures", file), fs.constants.COPYFILE_EXCL);
  }
  generate("suppliers");
  generate("purchasing");

  patch(server + "/GeexOrgGeex.Purchasing.Core.csproj", "  </ItemGroup>",
    '    <ProjectReference Include="../../GeexOrgGeex.Suppliers/GeexOrgGeex.Suppliers.Core/GeexOrgGeex.Suppliers.Core.csproj" />\n  </ItemGroup>');
  patch(server + "/Purchasing.Module.cs", "typeof(global::Geex.Common.GeexCommonModule)", "typeof(global::Geex.Common.GeexCommonModule), typeof(global::GeexOrgGeex.Suppliers.Core.SuppliersModule)");
  patch(model, "        uow.Attach(this);", "        SetDetails(uow, SupplierId, request.Lines, request.AttachmentIds);\n        uow.Attach(this);");
  patch(model, "        // <geex:edit>", "        CheckEdit(request);\n        // <geex:edit>");
  fs.writeFileSync(server + "/Entities/PurchaseOrder.Operations.cs", source("domain/PurchaseOrder.Operations.cs"));
  fs.writeFileSync(orderRequests, source("domain/OrderRequests.cs"));
  // The generated page cannot supply custom lines until append. SetDetails still rejects missing lines.
  patch(orderRequests, requiredLines, initialLines);

  patch(server + "/Purchasing.Permission.cs", "\n}", "\n" + actions.map(verb =>
    `    public static PurchasingPermission ${verb} { get; } = new("mutation_${actionName(verb)}");`).join("\n") + "\n}");
  patch(mutation, "        base.Configure(descriptor);", actions.map(verb =>
    `        descriptor.Field(x => x.${verb}PurchaseOrder(default!)).Authorize(PurchasingPermission.${verb});`).join("\n") +
    "\n        base.Configure(descriptor);");
  patch(mutation, "\n}", actions.map(verb => `

    public PurchaseOrder ${verb}PurchaseOrder(${verb}PurchaseOrderRequest request)
    {
        var entity = uow.Query<PurchaseOrder>().First(x => x.Id == request.Id);
        entity.${verb}(request);
        return entity;
    }`).join("") + "\n}");
  patch(operations, "  # <geex:brief>", "  status\n  total\n  # <geex:brief>");
  patch(operations, "  # <geex:detail>", "  lines { description quantity unitPrice amount }\n  attachmentIds\n  submittedById\n  decidedById\n  # <geex:detail>");
  fs.appendFileSync(operations, actions.map(verb => `
mutation ${actionName(verb)}($request: ${verb}PurchaseOrderRequest!) {
  ${actionName(verb)}(request: $request) { id status }
}
`).join(""));
  fs.writeFileSync(client + "/pages/status.ts", source("client/status.ts"));
  patch(client + "/pages/list.page.ts", 'import { Component, computed }', 'import { statusLabel } from "./status";\nimport { Component, computed }');
  patch(client + "/pages/list.page.ts", `    // </geex:columns>`, `    // </geex:columns>
    { title: this.labels.order.status, index: "status", width: 124, className: "text-center", format: item => statusLabel[item.status] },
    { title: this.labels.order.amount, index: "total", width: 144, className: "text-right" },`);
} else {
  assert.deepEqual(JSON.parse(read(".geex/business/purchasing.json")), JSON.parse(source("purchasing.json")),
    "Expected the registered purchasing module before the note field was added.");
  const reviewedEdit = /this\.RequireRevision\(request\.Id, request\.Revision\);\s*CheckEdit\(request\);/;
  assert.match(read(model), reviewedEdit);
  generate("purchasing-note");
  assert.match(read(model), reviewedEdit);
  assert.match(read(model), /request\.Note\.HasValue/);
  const [brief, detail] = read(operations).split("fragment PurchaseOrderDetail on PurchaseOrder {");
  assert.doesNotMatch(brief, /\blines\b/);
  assert.match(detail, /lines \{ description/);
  assert.match(detail, /\n  note\n/);

  for (const [locale, labels] of [["zh-CN", ["提交采购订单", "撤回采购订单", "通过采购订单", "驳回采购订单"]],
    ["en-US", ["Submit order", "Withdraw order", "Approve order", "Reject order"]]]) {
    fs.writeFileSync(client + "/i18n/order-" + locale + ".ts", source("client/i18n/" + locale + ".ts"));
    patch(client + "/i18n/" + locale + ".ts", "export default {", `import order from "./order-${locale}";\n\nexport default {\n  order,`);
    const entries = actions.map((verb, i) => "    purchasing_mutation_" + actionName(verb) + ": " + JSON.stringify(labels[i]) + ",");
    patch(client + "/i18n/" + locale + ".ts", "  permissionLabels: {", ["  permissionLabels: {", ...entries].join("\n"));
  }

  const editor = client + "/pages/edit.page.ts";
  patch(editor, 'import { Component }', 'import { Component, signal }');
  patch(editor, 'import { FormControl', source("client/imports.ts") + '\nimport { FormControl');
  patch(editor, "  // <geex:fields>", "  lines: PurchaseLineInput[];\n  attachmentIds: string[];\n  // <geex:fields>");
  patch(editor, "    // <geex:editable>", "    lines: value.lines, attachmentIds: value.attachmentIds,\n    // <geex:editable>");
  patch(editor, "imports: [SharedModule,", "imports: [SharedModule, GeexUploadComponent,");
  patch(editor, "  get labels()", source("client/actions.ts") + "\n  get labels()");
  patch(editor, "    this.showRecord(item);", `    await this.loadSuppliers("", item?.supplierId);
    if (params !== this.params()) return;
    this.showRecord(item);`);
  patch(editor, "if (!form) return this.bindForm(this.fb.build(controls));", `if (!form) {
      const next = this.fb.build(controls);
      if (!this.editable) next.disable({ emitEvent: false });
      return this.bindForm(next);
    }`);
  patch(editor, "allow: () => this.canEditRecord,", "allow: (latest: PurchaseOrderDetail) => this.canEditRecord && this.editableStatus(latest.status),");
  patch(editor, "      // <geex:reviewLabels>", "      lines: this.labels.order.lines, attachmentIds: this.labels.order.attachments,\n      // <geex:reviewLabels>");
  patch(editor, "      // <geex:controls>", `      lines: new FormControl<PurchaseLineInput[]>(item?.lines.map(({description, quantity, unitPrice}) =>
        ({ description, quantity, unitPrice })) ?? [{ description: "", quantity: 1, unitPrice: 1 }], { nonNullable: true }),
      attachmentIds: new FormControl<string[]>(item?.attachmentIds ?? [], { nonNullable: true }),
      // <geex:controls>`);
  patch(editor, "        // <geex:create>", "        lines: value.lines, attachmentIds: value.attachmentIds,\n        // <geex:create>");
  patch(editor, "    const item = this.entity;", "    if (!this.editable || !this.validLines) return false;\n    const item = this.entity;");
  fs.writeFileSync(client + "/pages/edit.page.html", source("client/edit.page.html"));
  patch(orderRequests, initialLines, requiredLines);
  assert.equal(read(orderRequests), source("domain/OrderRequests.cs"));
}
