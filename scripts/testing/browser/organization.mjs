import assert from "node:assert/strict";
import { button, row } from "./harness.mjs";

async function rename(page, original, name) {
  await row(page, original).getByText("编辑", { exact: true }).click();
  const editor = page.getByRole("dialog");
  await editor.locator('input[name="name"]').fill(name);
  return editor;
}

export async function failRename(page) {
  const draft = "到货质检组";
  const editor = await rename(page, "质检组", draft);
  await page.route("**/graphql/updateOrg*", route => route.abort("failed"), { times: 1 });
  await button(editor, "保存").click();
  await page.getByText("请求错误 0", { exact: true }).waitFor();
  assert.equal(await editor.locator('input[name="name"]').inputValue(), draft);
  assert.equal(await page.getByText("编辑组织成功", { exact: true }).count(), 0);
  assert.equal(await button(page, "重新刷新缓存").count(), 0);
  await page.reload();
  await row(page, "质检组").waitFor();
  assert.equal(await row(page, draft).count(), 0);
}

// Notifications can disappear before the member filter is ready.
async function observeNotifications(page) {
  return page.evaluateHandle(() => {
    const titles = new Set();
    const observer = new MutationObserver(() => {
      for (const title of document.querySelectorAll(".ant-notification-notice-message")) {
        if (title.innerText.trim()) titles.add(title.innerText.trim());
      }
    });
    observer.observe(document.body, { childList: true, subtree: true, characterData: true });
    return () => {
      observer.disconnect();
      return [...titles];
    };
  });
}

export async function recoverRename(t, page, member) {
  const own = async () => (await member.graphql("query { currentUser { orgs { id code name } } }")).currentUser.orgs;
  const [original] = await own();
  assert.equal(original.code, "returns");
  assert.equal(original.name, "退货组");

  const name = "售后验收组";
  const editor = await rename(page, original.name, name);
  const notifications = await observeNotifications(page);
  let updates = 0;
  page.on("request", req => {
    if (new URL(req.url()).pathname === "/graphql/updateOrg") updates++;
  });
  // Both the commit notification and the mutation receipt can trigger a cache read.
  const users = "**/graphql/usersCache*";
  await page.route(users, route => route.abort("failed"));
  await button(editor, "保存").click();
  const warning = page.getByText(/组织变更已保存.*缓存刷新失败/);
  await warning.waitFor();
  await row(page, name).waitFor();
  assert.deepEqual(await own(), [{ ...original, name }]);

  await page.unroute(users);
  const retry = button(page, "重新刷新缓存");
  async function failRetry(query, response) {
    const url = "**/graphql/" + query + "*";
    await page.route(url, route => route.fulfill(response));
    const [reply] = await Promise.all([page.waitForResponse(url), retry.click()]);
    await reply.finished();
    await retry.click({ trial: true });
    await warning.waitFor();
    await page.unroute(url);
  }
  await failRetry("orgsCache", {
    json: { data: null, errors: [{ message: "组织缓存暂不可用", path: ["orgsCache"] }] },
  });
  await failRetry("currentUser", { status: 503 });
  await retry.click();
  await retry.waitFor({ state: "hidden" });
  await warning.waitFor({ state: "hidden" });
  await row(page, name).getByText("查看成员", { exact: true }).click();
  await page.waitForURL(url => url.pathname === "/identity/user");
  await page.locator("nz-tree-select").getByText(name, { exact: true }).waitFor();
  await row(page, "returnsclerk").waitFor();
  assert.equal(await row(page, "sorter").count(), 0);
  assert.equal(updates, 1);
  await member.page.reload();
  await member.page.getByRole("navigation").getByText("returnsclerk", { exact: true }).waitFor();
  assert.deepEqual(await own(), [{ ...original, name }]);
  const titles = await notifications.evaluate(stop => stop());
  t.diagnostic(JSON.stringify({ org: original.id, name, updates, member: member.id, titles }));
  assert.deepEqual(titles, ["编辑组织成功"]);
}
