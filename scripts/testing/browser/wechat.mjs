import assert from "node:assert/strict";
import { button, openPage, reload, revisit, waitForQueries } from "./harness.mjs";

// Stand in for the external scan only. The return URI and state come from the real login page.
export async function scan(page, code) {
  await page.route("https://res.wx.qq.com/**/wxLogin.js", route => route.fulfill({
    contentType: "application/javascript",
    body: `window.WxLogin = function({ redirect_uri, state }) {
      const callback = new URL(decodeURIComponent(redirect_uri));
      if (callback.origin !== location.origin) throw new Error("Unexpected return origin");
      callback.searchParams.set("state", state);
      callback.searchParams.set("code", ${JSON.stringify(code)});
      location.assign(callback);
    };`,
  }));
  await revisit(page, "/messaging/unread");
  const tab = page.getByText("微信登录", { exact: true });
  await tab.waitFor();
  await waitForQueries(page);
  await tab.click();
  await page.waitForURL(url => url.pathname === "/authentication/user-login-link" || url.pathname === "/messaging/unread");
}

export async function linkAndRemove(t, app, visit) {
  const account = "wechatreader";
  const first = await openPage(t, app);
  await scan(first, "scan-link");
  await first.locator('input[autocomplete="username"]').fill(account);
  await first.locator('input[autocomplete="current-password"]').fill(app.password);
  await button(first, "登录并关联").click();
  await first.getByText("微信收货回执", { exact: true }).waitFor();

  const returning = await openPage(t, app);
  await scan(returning, "scan-existing");
  await returning.getByText("微信收货回执", { exact: true }).waitFor();
  await reload(returning);
  await returning.getByRole("navigation").getByText(account, { exact: true }).waitFor();

  const local = await visit(t, account, "/identity/me");
  await reload(returning);
  await returning.getByText("微信收货回执", { exact: true }).waitFor();
  const unlink = button(local.page, "解除关联");
  await unlink.click();
  const dialog = local.page.getByRole("dialog");
  await dialog.locator('input[autocomplete="current-password"]').fill(app.password);
  const [confirmation] = await Promise.all([
    local.page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/unlinkLogin"),
    button(dialog, "解除关联").click(),
  ]);
  assert.equal((await confirmation.json()).data?.unlinkLogin, true);
  await local.page.getByText("尚未关联微信", { exact: true }).waitFor();
  await reload(local.page);
  await local.page.getByText("尚未关联微信", { exact: true }).waitFor();
  const [denied] = await Promise.all([
    returning.waitForResponse(r => new URL(r.url()).pathname === "/idsvr/userinfo"),
    reload(returning),
  ]);
  assert.equal(denied.status(), 401);
  await returning.getByText(/当前登录会话已失效/).waitFor();
  await button(returning, /确\s*定/).click();
  await returning.locator('input[autocomplete="username"]').waitFor();
  assert.equal(await returning.getByText("微信收货回执", { exact: true }).count(), 0);
  const again = await openPage(t, app);
  await scan(again, "scan-unlinked");
  await button(again, "登录并关联").waitFor();
  t.diagnostic(JSON.stringify({ account, id: local.id, afterRemoval: "link required" }));
}
