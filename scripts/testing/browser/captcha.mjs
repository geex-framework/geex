import assert from "node:assert/strict";
import { button, failRequest, openPage, revisit } from "./harness.mjs";
import { scan } from "./wechat.mjs";

const policy = "/graphql/passwordLoginCaptchaRequired";
const setting = "AuthenticationRequirePasswordLoginCaptcha";
const username = 'input[autocomplete="username"]';
const password = 'input[autocomplete="current-password"]';
const challenge = 'input[formControlName="captcha"]';

async function read(editor, tenantCode) {
  const { settings } = await editor.graphql(`query($request: GetSettingsRequest!) {
    settings(request: $request) { items { name value writeTarget { scope scopedKey revision } restoreRevision } }
  }`, { request: { tenantCode, settingDefinitions: [setting] } });
  const current = settings.items.find(row => row.name === setting);
  assert.equal(current.writeTarget.scope, tenantCode ? "Tenant" : "Global");
  return current;
}

async function set(editor, tenantCode, value) {
  const { name, writeTarget } = await read(editor, tenantCode);
  const { editSetting } = await editor.graphql(`mutation($request: EditSettingRequest!) {
    editSetting(request: $request) { value }
  }`, { request: { name, ...writeTarget, value } });
  assert.equal(editSetting.value, value);
}

async function requireImage(page, submit) {
  await page.locator(challenge).waitFor();
  const image = page.locator('.captcha-row img');
  await image.waitFor();
  await image.evaluate(img => img.decode());
  assert.equal(await submit.isDisabled(), true);
}

export async function inheritCaptcha(t, app, editor, login) {
  const tenant = "east";
  const page = await openPage(t, app);
  const submit = button(page, "登录系统");
  async function load(expected) {
    const [response] = await Promise.all([
      page.waitForResponse(r => new URL(r.url()).pathname === policy),
      revisit(page, "/messaging/unread?__tenant=east"),
    ]);
    const { data, errors } = await response.json();
    assert.equal(errors, undefined);
    assert.equal(data.passwordLoginCaptchaRequired, expected);
    await page.getByText(tenant, { exact: true }).waitFor();
    await page.locator(username).fill("reader");
    await page.locator(password).fill(app.password);
  }
  await set(editor, undefined, true);
  try {
    await set(editor, tenant, false);
    await load(false);
    await page.locator(challenge).waitFor({ state: "hidden" });
    assert.equal(await submit.isEnabled(), true);
    const current = await read(editor, tenant);
    assert.ok(current.restoreRevision);
    const result = await editor.graphql(`mutation($revision: String!, $name: SettingDefinition!, $tenant: String!) {
      restoreTenantSettingInheritance(tenantCode: $tenant, name: $name, revision: $revision)
    }`, { revision: current.restoreRevision, name: setting, tenant });
    assert.equal(result.restoreTenantSettingInheritance, true);
    assert.equal((await read(editor, tenant)).restoreRevision, null);
    await load(true);
    await requireImage(page, submit);
  } finally {
    await set(editor, undefined, false);
  }
  await load(false);
  await login(page, "reader");
  await page.getByText("东仓到货通知", { exact: true }).waitFor();
}

export async function policyUnavailable(t, app, link) {
  const page = await openPage(t, app);
  const path = link ? "/authentication/user-login-link" : "/authentication/login";
  const waiting = Promise.withResolvers();
  const submit = button(page, link ? "登录并关联" : "登录系统");
  let held = false;
  await page.route("**" + policy + "*", async route => {
    if (new URL(page.url()).pathname !== path) return route.continue();
    held = true;
    await waiting.promise;
    await failRequest(route);
  });
  try {
    if (link) await scan(page, "scan-policy");
    else await page.goto("/authentication/login");
    await page.locator(username).fill("reader");
    await page.locator(password).fill(app.password);
    assert.ok(held, "Expected the anonymous policy request");
    assert.equal(await submit.isDisabled(), true);
  } finally {
    waiting.resolve();
  }
  await requireImage(page, submit);
}
