import assert from "node:assert/strict";
import { button, reload, row } from "./harness.mjs";

export async function importEmployees(t, hr, planner, xlsx, password) {
  const { page } = hr;
  const names = ["intake01", "intake02"];
  async function create(name) {
    const { createOrg } = await planner.graphql(`mutation($name: String!) {
      createOrg(request: {code: "dock", name: $name, orgType: Default}) { id }
    }`, { name });
    return createOrg;
  }
  async function readEmployees() {
    const { users } = await hr.graphql(`query {
      users(filter: {username: {in: ["intake01", "intake02"]}}) {
        items { id username roleNames orgs { id name } }
      }
    }`);
    return users.items.sort((a, b) => a.username.localeCompare(b.username));
  }
  const original = await create("原收货区");
  await button(page, /导入用户/).click();
  const modal = page.getByRole("dialog");
  const [template] = await Promise.all([
    page.waitForEvent("download"), button(modal, /下载模板/).click(),
  ]);
  const book = xlsx.readFile(await template.path());
  const sheet = book.Sheets[book.SheetNames[0]];
  xlsx.utils.sheet_add_aoa(sheet, [
    [names[0], password, "早班", "", "", "", "arrival"],
    [],
    [names[1], password, "晚班", "", "", "dock", "arrival"],
  ], { origin: "A2" });
  const buffer = xlsx.write(book, { type: "buffer", bookType: "xlsx" });
  const entry = modal.getByRole("row").filter({ hasText: names[1] });
  const confirm = button(modal, "确认导入");
  async function preview(target) {
    const [chooser] = await Promise.all([
      page.waitForEvent("filechooser"), button(modal, /选择 XLSX 并预检/).click(),
    ]);
    const [response] = await Promise.all([
      page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/previewUserImport"),
      chooser.setFiles({ name: "收货班组.xlsx", mimeType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", buffer }),
    ]);
    const { data, errors } = await response.json();
    assert.equal(errors, undefined);
    assert.equal(data.previewUserImport.references.organizations[0].id, target.id);
    await entry.getByText("4", { exact: true }).waitFor();
    await entry.getByText("通过", { exact: true }).waitFor();
    assert.deepEqual(await readEmployees(), []);
  }
  await preview(original);
  const { orgs, orgDeletionScope } = await planner.graphql(`query($id: String!) {
    orgs(filter: { id: { eq: $id } }) { items { ... on Org { id revision } } }
    orgDeletionScope(ids: [$id])
  }`, original);
  assert.deepEqual(orgDeletionScope, [original.id]);
  const { deleteOrg } = await planner.graphql(`mutation($targets: [RevisionTargetInput!]!, $expected: [String!]!) {
    deleteOrg(targets: $targets, expectedIds: $expected)
  }`, { targets: orgs.items, expected: orgDeletionScope });
  assert.equal(deleteOrg, true);
  const replacement = await create("新收货区");
  assert.notEqual(replacement.id, original.id);
  async function submit() {
    const [response] = await Promise.all([
      page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/importUsers"),
      confirm.click(),
    ]);
    const { data, errors } = await response.json();
    assert.equal(errors, undefined);
    return data.importUsers;
  }

  const rejected = await submit();
  assert.equal(rejected.createdCount, 0);
  assert.deepEqual(rejected.errors.map(error => error.rowNumber), [4]);
  await entry.getByText(/dock.*重新预检/).waitFor();
  assert.equal(await confirm.isDisabled(), true);
  assert.deepEqual(await readEmployees(), []);

  await preview(replacement);
  const accepted = await submit();
  assert.equal(accepted.createdCount, 2);
  assert.deepEqual(accepted.errors, []);
  await modal.waitFor({ state: "hidden" });
  for (const name of names) await row(page, name).waitFor();
  await reload(page);
  for (const name of names) await row(page, name).waitFor();
  const created = await readEmployees();
  assert.deepEqual(created.map(u => u.username), names);
  for (const user of created) assert.ok(user.roleNames.includes("收货员"));
  assert.deepEqual(created[0].orgs, []);
  assert.deepEqual(created[1].orgs, [{ id: replacement.id, name: "新收货区" }]);
  t.diagnostic(JSON.stringify({ replaced: original.id, approved: replacement.id, created }));
  return created;
}
