import assert from "node:assert/strict";
import { button, reload, row, waitForQueries } from "./harness.mjs";

const code = "coldhub";
const name = "冷链集散站";
const renamed = "冷链 & 北港";
const availability = "/graphql/setTenantAvailability";

async function impact(host, name, isEnabled, orgCount) {
  const { tenantImpact } = await host.graphql(`query($code: String!) {
    tenantImpact(code: $code) { code name isEnabled userCount enabledUserCount orgCount roleCount }
  }`, { code });
  assert.deepEqual(tenantImpact, { code, name, isEnabled, userCount: 1, enabledUserCount: 1, orgCount, roleCount: 2 });
}

export async function openSite(host, password) {
  const { page } = host;
  await button(page, "新建").click();
  const editor = page.getByRole("dialog");
  await editor.locator("#code").fill(code);
  await editor.locator("#name").fill(name);
  await editor.getByText("同时创建根组织和租户管理员", { exact: true }).click();
  await editor.locator("#adminUsername").fill("hubmanager");
  await editor.locator("#adminPassword").fill(password);
  const [receipt] = await Promise.all([
    page.waitForResponse(response => new URL(response.url()).pathname === "/graphql/createTenant"),
    button(editor, "保存").click(),
  ]);
  assert.equal(receipt.status(), 200);
  const { data, errors } = await receipt.json();
  assert.equal(errors, undefined);
  assert.equal(data.createTenant.code, code);
  await editor.waitFor({ state: "hidden" });
  await row(page, code).getByText(name, { exact: true }).waitFor();
  await reload(page);
  await row(page, code).getByText(name, { exact: true }).waitFor();
  await impact(host, name, true, 1);
}

async function sites(manager) {
  const { orgs } = await manager.graphql("query { orgs { items { id code name } } }");
  return orgs.items.sort((a, b) => a.code.localeCompare(b.code));
}

export async function suspendAndReopen(t, host, manager, signInAgain) {
  const initial = await sites(manager);
  assert.deepEqual(initial.map(o => [o.code, o.name]), [["root", name]]);
  const { page } = host;
  const site = row(page, code);
  const preview = page.getByRole("dialog").filter({ hasText: code });
  const orgCount = n => preview.getByRole("row", { name: new RegExp("组织\\s*" + n + "\\s*角色\\s*2") });
  await site.getByText("停用", { exact: true }).click();
  await orgCount(1).waitFor();
  const title = text => preview.getByText(text, { exact: true }).waitFor();
  await title("停用 " + name);

  // The site and its name change between confirmation and the server's version check.
  const pending = Promise.withResolvers();
  await page.route("**" + availability + "*", pending.resolve, { times: 1 });
  async function changeSite() {
    const route = await pending.promise;
    const { createOrg } = await manager.graphql(`mutation {
      createOrg(request: { code: "dock", name: "签收站", orgType: Default }) { id code name }
    }`);
    const { tenantPermissionOptions } = await host.graphql(`query($code: String) {
      tenantPermissionOptions(code: $code) { tenantRevision }
    }`, { code });
    const { editTenant } = await host.graphql(`mutation($request: EditTenantRequest!) {
      editTenant(request: $request) { code name }
    }`, { request: { code, name: renamed, revision: tenantPermissionOptions.tenantRevision } });
    assert.deepEqual(editTenant, { code, name: renamed });
    await route.continue();
    return createOrg;
  }
  async function confirm(action, status) {
    const [response] = await Promise.all([
      page.waitForResponse(r => new URL(r.url()).pathname === availability),
      button(preview, action).click(),
    ]);
    assert.equal(response.status(), status);
    if (status === 200) {
      assert.equal((await response.json()).data.setTenantAvailability, action === "启用");
      await preview.waitFor({ state: "hidden" });
    }
  }
  const [dock] = await Promise.all([changeSite(), confirm("停用", 409)]);
  const conflict = page.getByRole("dialog").filter({ hasText: "数据已发生变化" });
  await button(conflict, "暂不刷新").click();
  await conflict.waitFor({ state: "hidden" });
  await orgCount(1).waitFor();
  await title("停用 " + name);
  await button(preview, "停用").click();
  await button(conflict, "刷新数据").click();
  await orgCount(2).waitFor();
  await title("停用 " + renamed);
  await impact(host, renamed, true, 2);
  const updated = [dock, ...initial];
  assert.deepEqual(await sites(manager), updated);

  async function oldSessionRejected() {
    const result = await manager.execute("query { orgs { items { id } } }", {}, 401);
    assert.ok(result.errors?.length);
  }
  // The queued Org/Tenant notifications recheck the preview after the conflict dialog closes.
  await waitForQueries(page);
  await confirm("停用", 200);
  await site.getByText("已停用", { exact: true }).waitFor();
  await impact(host, renamed, false, 2);
  await oldSessionRejected();
  await button(page, "English").click();
  await site.getByText("Enable", { exact: true }).click();
  await title("Enable " + renamed);
  await button(preview, "Cancel").click();
  await preview.waitFor({ state: "hidden" });
  await button(page, "简体中文").click();
  await site.getByText("启用", { exact: true }).click();
  await orgCount(2).waitFor();
  await title("启用 " + renamed);
  await confirm("启用", 200);
  await reload(page);
  await site.getByText("已启用", { exact: true }).waitFor();
  await impact(host, renamed, true, 2);
  await oldSessionRejected();
  const renewed = await signInAgain();
  assert.equal(renewed.id, manager.id);
  assert.deepEqual(await sites(renewed), updated);
  t.diagnostic(JSON.stringify({ code, manager: renewed.id, sites: updated }));
}
