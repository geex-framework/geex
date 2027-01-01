import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { promisify } from "node:util";
import { after, beforeEach, test } from "node:test";
import { createRequire } from "node:module";
import { join, resolve } from "node:path";
import { button, failRequest, loseReceipt, openPage, reload, revisit, row, start, waitForQueries } from "./harness.mjs";
import { approvalTask, confirmOpinion, prepareInspection, repeatReview, startApproval } from "./approvals.mjs";
import { changeAvailability } from "./handover.mjs";
import { backupAndExpire, watchBackups } from "./backups.mjs";
import { inheritCaptcha, policyUnavailable } from "./captcha.mjs";
import { importEmployees } from "./import-users.mjs";
import { failRename, recoverRename, retireBranch } from "./organization.mjs";
import { concurrentRefund, recoverRefund, reviewLatePayment } from "./payments.mjs";
import { transferAfterRevocation } from "./permissions.mjs";
import { openSite, suspendAndReopen } from "./tenants.mjs";
import { linkAndRemove, scan } from "./wechat.mjs";

const modules = resolve(process.env.GEEX_BROWSER_MODULES ?? join(import.meta.dirname, "../../../frontend_libs/geex-angular/node_modules"));
const xlsx = createRequire(import.meta.url)(join(modules, "xlsx"));
const inbox = "/messaging/unread";
const resources = new AsyncDisposableStack();
let app, startup;

// A name filter can exclude every test. Start the shared host only for a matching case.
beforeEach(async t => {
  startup ??= start(t, resources);
  app = await startup;
});
after(() => resources.disposeAsync());

async function visit(t, username, path, server = app) {
  const page = await openPage(t, server);
  await page.goto(path);
  return { ...await signIn(page, username), page };
}

async function signIn(page, username, password = app.password) {
  await page.locator('input[autocomplete="username"]').fill(username);
  await page.locator('input[autocomplete="current-password"]').fill(password);
  const [profile] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/currentUser"),
    button(page, "登录系统").click(),
  ]);
  const { data, errors } = await profile.json();
  assert.equal(errors, undefined);
  assert.equal(data.currentUser.username, username);
  await page.getByRole("navigation").getByText(username, { exact: true }).waitFor();

  // Read back as the signed-in user. Signing in again would revoke this session.
  const authorization = await profile.request().headerValue("authorization");
  assert.ok(authorization);
  async function execute(query, variables = {}, status = 200) {
    const response = await page.request.post("/graphql", { headers: { authorization }, data: { query, variables } });
    assert.equal(response.status(), status);
    return response.json();
  }
  return {
    id: data.currentUser.id, execute,
    async graphql(query, variables) {
      const result = await execute(query, variables);
      assert.equal(result.errors, undefined);
      return result.data;
    },
  };
}

async function receipts(actor) {
  const data = await actor.graphql(`query {
    unreadMessages(take: 50) { totalCount items { id title receipt { generation } } }
    readMessages(take: 50) { totalCount items { id title } }
  }`);
  return { unread: data.unreadMessages, read: data.readMessages };
}

test("sign-in and reload preserve the requested inbox and its business parameters", async t => {
  const page = await openPage(t, app);
  const target = "/messaging/unread?code=inventory&state=open#pending";
  await page.goto(target);
  await page.waitForURL("**/authentication/login?*");
  assert.equal(new URL(page.url()).searchParams.get("redirect_uri"), target);
  await signIn(page, "reader");
  const notice = page.getByRole("row").filter({ hasText: "仓库盘点通知" });
  await notice.waitFor();
  assert.equal(page.url(), app.baseURL + target);
  await reload(page);
  await notice.waitFor();
  assert.equal(page.url(), app.baseURL + target);

  const another = await page.context().newPage();
  await another.goto(inbox);
  await row(another, "仓库盘点通知").waitFor();
  await another.close();
});

async function startPrivateShift(t) {
  const page = await openPage(t, app);
  await page.goto(inbox);
  await page.getByRole("checkbox", { name: "记住登录状态" }).uncheck();
  await signIn(page, "temporary");
  await row(page, "交接班安排").waitFor();
  return page;
}

test("a tab-only sign-in survives reload without signing another tab in", async t => {
  const page = await startPrivateShift(t);
  const another = await page.context().newPage();
  await another.goto(inbox);
  await another.waitForURL("**/authentication/login?*");
  await button(another, "登录系统").waitFor();
  assert.equal(await another.getByText("交接班安排").count(), 0);
  await another.close();
  await reload(page);
  await row(page, "交接班安排").waitFor();
});

test("module discovery failure blocks login until retry restores the requested tenant", async t => {
  const page = await openPage(t, app);
  const target = inbox + "?__tenant=east&search=到货";
  const operations = [];
  page.on("request", request => operations.push(new URL(request.url()).pathname));
  await page.route("**/graphql/enabledModules*", route => failRequest(route), { times: 1 });
  await page.goto(target);
  const retry = button(page, "重试");
  await retry.waitFor();
  assert.equal(new URL(page.url()).pathname, "/exception/500");
  assert.equal(await button(page, "登录系统").count(), 0);
  assert.equal(operations.includes("/graphql/checkTenant"), false);
  await retry.click();
  await button(page, "登录系统").waitFor();
  await page.getByText("east", { exact: true }).waitFor();
  assert.equal(operations.filter(path => path === "/graphql/enabledModules").length, 2);
  await signIn(page, "reader");
  await row(page, "东仓到货通知").waitFor();
  assert.equal(new URL(page.url()).searchParams.get("search"), "到货");
});

test("without the multi-tenant module a saved tenant is ignored and a stale deep link cannot resume host work", async t => {
  const server = await app.singleTenant(t);
  const page = await openPage(t, server);
  const modules = await page.request.post("/graphql", { data: { query: "{ enabledModules }" } });
  assert.equal(modules.status(), 200);
  const { data, errors } = await modules.json();
  assert.equal(errors, undefined);
  assert.ok(data.enabledModules.includes("authentication"));
  assert.ok(!data.enabledModules.includes("multiTenant"));
  assert.ok(!data.enabledModules.includes("payments"));
  await page.context().addCookies([{ name: "__tenant", value: "east", url: server.baseURL }]);
  const operations = [];
  page.on("request", request => operations.push(new URL(request.url()).pathname));
  const noSelection = async () => {
    assert.equal(await page.locator(".tenant-info, .tenant-switch, .tenant-code").count(), 0);
    assert.doesNotMatch(await page.locator("body").innerText(), /租户|东仓/);
  };
  await page.goto(inbox);
  await button(page, "登录系统").waitFor();
  await noSelection();
  assert.equal(operations.filter(path => path === "/graphql/enabledModules").length, 1);
  if (process.env.GEEX_BROWSER_EVIDENCE) await page.screenshot({ path: join(process.env.GEEX_BROWSER_EVIDENCE, "host-login.png") });
  await signIn(page, "reader");
  await row(page, "仓库盘点通知").waitFor();
  await reload(page);
  await row(page, "仓库盘点通知").waitFor();
  await revisit(page, "/multi-tenant");
  await page.getByText("404 页面不存在", { exact: true }).waitFor();
  await noSelection();
  await revisit(page, inbox + "?__tenant=east&_autoLogin=1");
  await button(page, "重试").waitFor();
  await noSelection();
  assert.equal(new URL(page.url()).pathname, "/authentication/login");
  assert.equal(await row(page, "仓库盘点通知").count(), 0);
  await reload(page);
  await button(page, "重试").waitFor();
  await noSelection();
  await page.getByRole("link", { name: "返回首页" }).click();
  await row(page, "仓库盘点通知").waitFor();
  assert.deepEqual(operations.filter(path => /\/graphql\/(checkTenant|tenants|tenant|tenantImpact)$/.test(path)), []);
});

test("single-tenant registration, password recovery and account linking have no tenant controls", async t => {
  const page = await openPage(t, await app.singleTenant(t));
  for (const action of ["register", "forgot-password", "user-login-link"]) {
    if (action === "user-login-link") {
      await scan(page, "scan-host-link");
      await button(page, "登录并关联").waitFor();
    } else {
      await page.goto("/authentication/" + action);
      await page.locator("form.auth-form").first().waitFor();
    }
    await waitForQueries(page);
    assert.equal(new URL(page.url()).pathname, "/authentication/" + action);
    if (action === "forgot-password") {
      await page.getByText("未启用短信找回密码, 请联系管理员.", { exact: true }).waitFor();
    }
    assert.equal(await page.locator(".tenant-info, .tenant-switch, .tenant-code").count(), 0);
    assert.doesNotMatch(await page.locator("body").innerText(), /租户/);
  }
});

test("single-tenant role editing omits absent permissions from preview and replaces the full grant set", async t => {
  const server = await app.singleTenant(t);
  const { graphql, id, page } = await visit(t, "hosteditor", "/identity/role", server);
  const { userPermissionDetails } = await graphql("query($id: String!) { userPermissionDetails(userId: $id) { items { permission } } }", { id });
  assert.ok(userPermissionDetails.items.some(item => item.permission === "identity_query_users"));
  assert.ok(!userPermissionDetails.items.some(item => item.permission.startsWith("multiTenant_")));
  const { roles } = await graphql('{ roles(filter: { code: { eq: "stock" } }) { items { id } } }');
  const role = roles.items[0].id;
  assert.match(server.database, /^geex_browser_[a-f0-9]{32}$/);
  async function stored() {
    const { stdout } = await promisify(execFile)("mongoexport", [
      "--host", "127.0.0.1", "--port", process.env.GEEX_BROWSER_MONGO_PORT, "--db", server.database,
      "--collection", "CasbinRule", "--jsonArray",
    ], { windowsHide: true, timeout: 15000 });
    return JSON.parse(stdout).filter(r => (r.V0 ?? r.v0) === role).map(r => r.V1 ?? r.v1).sort();
  }
  assert.deepEqual(await stored(), ["multiTenant"]);
  const { rolePermissionPreview, roleAssignablePermissions } = await graphql(`query($role: String!) {
    roleAssignablePermissions(roleId: $role)
    rolePermissionPreview(roleId: $role, allowedPermissions: [identity_query_users]) {
      permissionRevision before added removed
    }
  }`, { role });
  assert.ok(!roleAssignablePermissions.some(key => key.startsWith("multiTenant_")));
  assert.deepEqual(rolePermissionPreview.before, []);
  assert.deepEqual(rolePermissionPreview.removed, []);
  assert.deepEqual(rolePermissionPreview.added, ["identity_query_users"]);
  await row(page, "盘点员").waitFor();
  await revisit(page, "/identity/role/edit/" + role);
  const tree = page.locator("app-permissions");
  const search = tree.getByRole("searchbox");
  await search.fill("multiTenant");
  await tree.getByText("没有匹配的权限", { exact: true }).waitFor();
  await search.fill("identity_query_users");
  const users = tree.locator(".ant-tree-treenode").filter({ hasText: "identity_query_users" });
  await users.locator(".ant-tree-checkbox").click();
  await button(page, /保\s*存/).click();
  const preview = page.getByRole("dialog").filter({ hasText: "确认角色权限变更" });
  await preview.getByText("查询用户", { exact: false }).first().waitFor();
  assert.doesNotMatch(await preview.innerText(), /租户|multiTenant/);
  const [write] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/authorize"),
    button(preview, "确认并保存").click(),
  ]);
  const request = write.request().postDataJSON().variables.request;
  assert.deepEqual(request.allowedPermissions, ["identity_query_users"]);
  assert.equal(request.permissionRevision, rolePermissionPreview.permissionRevision);
  assert.equal((await write.json()).data.authorize, true);
  assert.deepEqual(await stored(), ["identity"]);
});

test("only an available tenant is remembered and its same-named account sees its own inbox", async t => {
  const page = await openPage(t, app);
  await page.goto(inbox);
  const selection = page.getByText("east", { exact: true });
  const code = page.getByLabel("租户编码");
  await button(page, "切换").click();
  await code.fill("east");
  await button(page, "确认").click();
  await selection.waitFor();
  await button(page, "切换").click();
  for (const [value, reason] of [["unknown", "租户不存在, 请核对编码."], ["closed", "租户已停用, 请重新选择."]]) {
    await code.fill(value);
    await button(page, "确认").click();
    await page.getByText(reason, { exact: true }).waitFor();
    assert.ok(await selection.isVisible());
  }
  await reload(page);
  await selection.waitFor();
  await signIn(page, "reader");
  await row(page, "东仓到货通知").waitFor();
  assert.equal(await row(page, "仓库盘点通知").count(), 0);
  await reload(page);
  await row(page, "东仓到货通知").waitFor();
  await page.getByText("未读消息 (1)", { exact: true }).waitFor();
});

test("SMS recovery returns to the east dispatch order and leaves the host account with the same phone unchanged", async t => {
  const previous = await visit(t, "routelead", inbox + "?__tenant=east", await app.peer(t));
  await row(previous.page, "东仓派车").waitFor();
  const target = inbox + "?code=dispatch&state=open#today";
  const password = app.password + "New";
  const secrets = [password];
  const page = await openPage(t, app, secrets);
  await page.goto(inbox + "?__tenant=east&code=dispatch&state=open#today");
  await page.getByRole("link", { name: /忘记密码/ }).click();
  await page.waitForURL(url => url.pathname === "/authentication/forgot-password");
  assert.equal(new URL(page.url()).searchParams.get("redirect_uri"), target);
  await page.locator("#phoneNumber").fill("13900007166");
  const [sent] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/generateCaptcha"),
    button(page, "获取验证码").click(),
  ]);
  assert.equal(sent.status(), 200);
  const code = await app.readRecoverySms();
  secrets.push(code);
  await page.locator("#captcha").fill(code);
  await page.locator("#password").fill(password);
  await page.locator("#confirm").fill(password);
  await button(page, "重设密码").click();
  await page.getByText("密码已重设, 请用新密码重新登录.", { exact: true }).waitFor();
  await page.waitForURL(url => url.pathname === "/authentication/login");
  assert.equal(new URL(page.url()).searchParams.get("redirect_uri"), target);
  // Check the old session before the new login can revoke it.
  const rejected = await previous.execute("query { unreadMessages { totalCount } }", {}, 401);
  assert.ok(rejected.errors?.length);
  const renewed = await signIn(page, "routelead", password);
  assert.equal(renewed.id, previous.id);
  await row(page, "东仓派车").waitFor();
  assert.equal(page.url(), app.baseURL + target);
  await reload(page);
  await row(page, "东仓派车").waitFor();
  assert.equal(await row(page, "宿主路线").count(), 0);
  const host = await visit(t, "routelead", inbox);
  assert.notEqual(host.id, renewed.id);
  await row(host.page, "宿主路线").waitFor();
  assert.equal(await row(host.page, "东仓派车").count(), 0);
});

async function acknowledge(page) {
  const [saved] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/markMessagesRead"),
    button(page, "标记已读").click(),
  ]);
  const result = await saved.json();
  assert.equal(result.errors, undefined);
  assert.equal(result.data.markMessagesRead, true);
  await page.getByText("已标记为已读", { exact: true }).waitFor();
}

test("read receipts survive re-entry and the next account cannot see the previous inbox", async t => {
  const page = await openPage(t, app);
  await page.goto(inbox);
  const packer = await signIn(page, "packer");
  await row(page, "装箱复核").getByRole("checkbox").check();
  await acknowledge(page);
  await reload(page);
  await row(page, "退货待办").waitFor();
  assert.equal(await row(page, "装箱复核").count(), 0);
  const saved = await receipts(packer);
  assert.deepEqual(saved.read.items.map(item => item.title), ["装箱复核"]);
  assert.deepEqual(saved.unread.items.map(item => item.title), ["退货待办"]);

  await button(page, "退出登录").click();
  await page.waitForURL("**/authentication/login");
  await signIn(page, "driver");
  await row(page, "派车单").waitFor();
  await reload(page);
  await row(page, "派车单").waitFor();
  assert.equal(await row(page, "退货待办").count(), 0);
  assert.equal(await row(page, "装箱复核").count(), 0);
});

test("the downloaded workbook and the saved receipts match the same cross-page selection", async t => {
  const page = await openPage(t, app);
  await page.goto(inbox);
  const clerk = await signIn(page, "clerk");
  const titles = Array.from({ length: 51 }, (_, i) => "发货单-" + String(i + 1).padStart(3, "0"));
  await page.getByText("未读消息 (51)", { exact: true }).waitFor();
  const visible = page.getByRole("row").filter({ hasText: "发货单-" });
  await visible.first().waitFor();
  const firstPage = await visible.count();
  assert.ok(firstPage > 0 && firstPage < titles.length);
  await page.locator("thead").getByRole("checkbox").check();
  await page.getByText("已选择 " + firstPage + " 项", { exact: true }).waitFor();
  await button(page, "全选").click();
  await page.getByText("已跨页选择 51 项", { exact: true }).waitFor();
  const firstTitle = await visible.first().getByText(/^发货单-/).innerText();
  await page.getByText("2", { exact: true }).click();
  await row(page, firstTitle).waitFor({ state: "hidden" });
  const exempt = await visible.first().getByText(/^发货单-/).innerText();
  assert.ok(titles.includes(exempt));
  await row(page, exempt).getByRole("checkbox").uncheck();
  await page.getByText("已跨页选择 50 项", { exact: true }).waitFor();

  const [file] = await Promise.all([page.waitForEvent("download"), button(page, "导出").click()]);
  if (process.env.GEEX_BROWSER_EVIDENCE) await file.saveAs(join(process.env.GEEX_BROWSER_EVIDENCE, "inbox.xlsx"));
  const book = xlsx.readFile(await file.path());
  const [header, ...rows] = xlsx.utils.sheet_to_json(book.Sheets[book.SheetNames[0]], { header: 1 });
  assert.deepEqual(header, ["内容", "类型", "级别", "时间"]);
  const expected = titles.filter(title => title !== exempt);
  assert.deepEqual(rows.map(([title]) => title).sort(), expected);
  assert.ok(rows.every(([, type, severity, time]) => type === "Notification" && severity === "Info" && time));

  await acknowledge(page);
  await reload(page);
  await row(page, exempt).waitFor();
  const { unread, read } = await receipts(clerk);
  assert.equal(unread.totalCount, 1);
  assert.equal(unread.items[0].title, exempt);
  assert.equal(read.totalCount, 50);
  assert.deepEqual(read.items.map(item => item.title).sort(), expected);
});

async function enterInbox(t, username) {
  const actor = await visit(t, username, inbox);
  await actor.page.getByText("未读消息 (0)", { exact: true }).waitFor();
  return actor;
}

async function chooseRecipient(page, name) {
  const modal = page.getByRole("dialog");
  const input = modal.getByRole("textbox");
  await input.click();
  await input.fill(name);
  await page.getByTitle(name, { exact: true }).click();
  await input.press("Escape");
}

async function conflictAfterSend(page, operation, submit, send) {
  const path = "/graphql/" + operation;
  const resent = Promise.withResolvers();
  await page.route("**" + path + "*", async route => {
    try {
      await send();
      resent.resolve();
    } catch (error) {
      resent.reject(error);
    } finally {
      await route.continue();
    }
  }, { times: 1 });
  const [response] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === path),
    submit.click(),
    resent.promise,
  ]);
  assert.equal(response.status(), 409);
  assert.equal((await response.json()).errors?.[0].extensions.reason, "SelectionChanged");
}

async function prepareNotice(dispatcher, receiver, title) {
  const { createMessage } = await dispatcher.graphql(`mutation($title: String!) {
    createMessage(request: { text: $title }) { id }
  }`, { title });
  async function send() {
    const { messages } = await dispatcher.graphql(`query($id: String!) {
      messages(filter: { id: { eq: $id } }) { items { revision } }
    }`, { id: createMessage.id });
    const { sendMessage } = await dispatcher.graphql(`mutation($id: String!, $revision: String!, $user: String!) {
      sendMessage(request: { messageId: $id, revision: $revision, toUserIds: [$user] })
    }`, { id: createMessage.id, revision: messages.items[0].revision, user: receiver.id });
    assert.equal(sendMessage, true);
  }
  return { id: createMessage.id, send };
}

test("a resend during acknowledgement requires a fresh choice and leaves the entire batch unread", async t => {
  const page = await openPage(t, app);
  await page.goto(inbox);
  const inspector = await signIn(page, "inspector");
  const original = row(page, "保留的验收通知");
  await original.waitFor();

  const writer = await openPage(t, app);
  await writer.goto(inbox);
  const dispatcher = await signIn(writer, "dispatcher");
  const { id, send } = await prepareNotice(dispatcher, inspector, "到货复核");

  await send();
  const arriving = row(page, "到货复核");
  await arriving.waitFor();
  await reload(page);
  await arriving.waitFor();
  await waitForQueries(page);
  await original.getByRole("checkbox").check();
  await arriving.getByRole("checkbox").check();
  await page.getByText("已选择 2 项", { exact: true }).waitFor();

  // The second dispatch wins the write race. Delay background reads until the user confirms refresh.
  const background = Promise.withResolvers();
  const refresh = "**/graphql/unreadMessages*";
  await page.route(refresh, async route => {
    await background.promise;
    await route.continue();
  });
  try {
    await conflictAfterSend(page, "markMessagesRead", button(page, "标记已读"), send);
    await page.getByText("数据已发生变化", { exact: true }).waitFor();
    const rejected = await receipts(inspector);
    assert.equal(rejected.read.totalCount, 0);
    assert.deepEqual(rejected.unread.items.map(item => item.title).sort(), ["保留的验收通知", "到货复核"]);
    await button(page, "刷新数据").click();
  } finally {
    background.resolve();
    await page.unrouteAll({ behavior: "wait" });
  }
  await page.getByText("已选择 0 项", { exact: true }).waitFor();
  await waitForQueries(page);
  await arriving.getByRole("checkbox").check();
  await acknowledge(page);
  await reload(page);
  await original.waitFor();
  assert.equal(await arriving.count(), 0);
  const saved = await receipts(inspector);
  assert.deepEqual(saved.read.items.map(item => item.id), [id]);
  assert.deepEqual(saved.unread.items.map(item => item.title), ["保留的验收通知"]);
});

test("an inbox refresh keeps an unchanged delivery selected and the toolbar usable", async t => {
  const page = await openPage(t, app);
  await page.goto(inbox);
  await signIn(page, "stockkeeper");
  const notice = row(page, "仓库盘点通知");
  await notice.waitFor();
  await waitForQueries(page);
  await notice.getByRole("checkbox").check();
  await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/unreadMessages"),
    button(page, "刷新").click(),
  ]);
  await page.getByText("已选择 1 项", { exact: true }).waitFor();
  await button(page, "清空选择").click();
  await page.getByText("已选择 0 项", { exact: true }).waitFor();
  assert.equal(await notice.getByRole("checkbox").isChecked(), false);
});

async function writeMessage(text, value) {
  await text.click();
  await text.fill(value);
  assert.equal(await text.inputValue(), value);
}

test("a publisher corrects a draft, sends it to two stations and recalls only the north copy", async t => {
  const page = await openPage(t, app);
  await page.goto("/messaging/admin");
  const author = await signIn(page, "publisher");
  const modal = page.getByRole("dialog");
  const provisional = "明日 10 时发车";
  const final = "明日 11 时发车";
  const text = modal.locator("textarea");

  const paths = ["/graphql/messages", "/graphql/unreadMessages"];
  const reads = new Set();
  page.on("request", request => {
    if (paths.includes(new URL(request.url()).pathname)) reads.add(request);
  });

  async function submitAndReadBack(action, confirmation) {
    reads.clear();
    await button(modal, action).click();
    await page.getByText(confirmation, { exact: true }).waitFor();
    await t.waitFor(() => {
      const observed = [...reads].map(request => new URL(request.url()).pathname);
      for (const path of paths) assert.ok(observed.includes(path), "Missing read: " + path);
    }, { timeout: 15000 });
    await waitForQueries(page);
    for (const request of reads) {
      const response = await request.response();
      assert.ok(response?.ok(), "Failed read: " + new URL(request.url()).pathname);
      const { data, errors } = await response.json();
      assert.equal(errors, undefined);
      if (data.messages) assert.deepEqual(data.messages.items.map(item => item.title), [final]);
    }
  }

  await button(page, "新建消息").click();
  await writeMessage(text, provisional);
  await button(modal, "保存").click();
  const edit = await row(page, provisional).getByText("编辑", { exact: true }).elementHandle();
  await edit.click();
  await t.waitFor(async () => assert.equal(await text.inputValue(), provisional), { timeout: 15000 });
  await writeMessage(text, final);
  await submitAndReadBack("保存", "修改成功");
  await row(page, final).waitFor();
  assert.ok(await edit.evaluate(node => node.isConnected), "Refreshing the same message must preserve its edit control");
  await reload(page);
  const notice = row(page, final);
  await notice.waitFor();
  assert.equal(await row(page, provisional).count(), 0);

  async function station(name, initial) {
    const inboxPage = await openPage(t, app);
    await inboxPage.goto(inbox);
    const account = await signIn(inboxPage, name);
    await row(inboxPage, initial).waitFor();
    return { inboxPage, account, notice: row(inboxPage, final) };
  }
  const north = await station("north", "北站交接");
  const south = await station("south", "南站交接");
  await notice.getByText("发送", { exact: true }).click();
  await chooseRecipient(page, "north");
  await chooseRecipient(page, "south");
  await submitAndReadBack("发送", "发送成功");
  await north.notice.waitFor();
  await south.notice.waitFor();

  await reload(page);
  await notice.getByText("撤回分发", { exact: true }).click();
  await chooseRecipient(page, "north");
  await button(modal, "撤回分发").click();
  await page.getByText("撤回成功", { exact: true }).waitFor();
  await north.notice.waitFor({ state: "hidden" });
  await reload(north.inboxPage);
  await reload(south.inboxPage);
  await row(north.inboxPage, "北站交接").waitFor();
  await south.notice.waitFor();
  assert.equal(await north.notice.count(), 0);
  assert.deepEqual((await receipts(north.account)).unread.items.map(item => item.title), ["北站交接"]);
  assert.deepEqual((await receipts(south.account)).unread.items.map(item => item.title).sort(), ["南站交接", final]);
  const { messages } = await author.graphql("query { messages { items { title } } }");
  assert.deepEqual(messages.items.map(item => item.title), [final]);
});

test("a failed later page keeps the last complete inbox until the user refreshes", async t => {
  const page = await openPage(t, app);
  await page.goto(inbox);
  const reviewer = await signIn(page, "reviewer");
  const count = total => page.getByText("未读消息 (" + total + ")", { exact: true });
  await count(51).waitFor();
  const writer = await openPage(t, app);
  await writer.goto(inbox);
  const dispatcher = await signIn(writer, "coordinator");
  const title = "临时抽检";
  const { send } = await prepareNotice(dispatcher, reviewer, title);

  // Interrupt only the later page. The first page, push and retry all come from the real host.
  const url = "**/graphql/unreadMessages*";
  const laterPage = request => new URL(request.url()).pathname === "/graphql/unreadMessages"
    && request.postDataJSON().variables.skip > 0;
  await page.route(url, route => laterPage(route.request()) ? failRequest(route, "connectionfailed") : route.continue());
  await Promise.all([
    page.waitForResponse(async response => new URL(response.url()).pathname === "/graphql/unreadMessages"
      && (await response.json()).data.unreadMessages.totalCount === 52),
    page.waitForEvent("requestfailed", { predicate: laterPage }),
    send(),
  ]);
  const warning = page.getByText("加载未读消息失败, 请刷新重试.", { exact: true });
  await warning.first().waitFor();
  await count(51).waitFor();
  assert.equal(await row(page, title).count(), 0);
  await page.getByText("6", { exact: true }).click();
  await row(page, "待验单-001").waitFor();
  await page.unroute(url);
  await button(page, "刷新").click();
  await count(52).waitFor();
  await warning.first().waitFor({ state: "hidden" });
  await page.getByText("1", { exact: true }).click();
  await row(page, title).waitFor();
  await reload(page);
  await count(52).waitFor();
  await row(page, title).waitFor();
});

test("concurrent editors review the conflict and keep both changes only after an explicit save", async t => {
  const admin = "/messaging/admin";
  const page = await openPage(t, app);
  await page.goto(admin);
  const editor = await signIn(page, "editor");
  const initial = "周五仓库盘点";
  const draft = "周六仓库盘点";
  const { createMessage } = await editor.graphql(`mutation($title: String!) {
    createMessage(request: { text: $title, severity: Info }) { id }
  }`, { title: initial });
  const stored = async () => {
    const { messages } = await editor.graphql(`query($id: String!) {
      messages(filter: { id: { eq: $id } }) { items { title severity } }
    }`, { id: createMessage.id });
    assert.equal(messages.items.length, 1);
    return messages.items[0];
  };

  await row(page, initial).waitFor();
  await reload(page);
  const other = await page.context().newPage();
  await other.goto(admin);
  await row(page, initial).getByText("编辑", { exact: true }).click();
  const text = page.getByRole("dialog").locator("textarea");
  await writeMessage(text, draft);
  await row(other, initial).getByText("编辑", { exact: true }).click();
  const second = other.getByRole("dialog");
  await second.locator("nz-select").click();
  await other.getByTitle("Warn", { exact: true }).click();
  await button(second, "保存").click();
  await other.getByText("修改成功", { exact: true }).waitFor();

  const review = page.getByRole("dialog").filter({ hasText: "数据已发生变化" });
  await review.waitFor();
  const values = label => review.getByRole("row").filter({ hasText: label }).getByRole("cell").allInnerTexts();
  assert.deepEqual(await values("内容"), [initial, initial, draft]);
  assert.deepEqual(await values("级别"), ["Info", "Warn", "沿用最新值"]);
  await button(review, "暂不刷新").click();
  await review.waitFor({ state: "hidden" });
  assert.equal(await text.inputValue(), draft);
  assert.deepEqual(await stored(), { title: initial, severity: "Warn" });

  await button(page, "保存").click();
  await button(review, "保留修改并允许本次覆盖").click();
  await review.waitFor({ state: "hidden" });
  assert.equal(await text.inputValue(), draft);
  await page.getByRole("dialog").getByText("Warn", { exact: true }).waitFor();
  assert.deepEqual(await stored(), { title: initial, severity: "Warn" });
  await button(page, "保存").click();
  await page.getByText("修改成功", { exact: true }).waitFor();
  await row(other, draft).getByText("Warn", { exact: true }).waitFor();
  await reload(other);
  await row(other, draft).getByText("Warn", { exact: true }).waitFor();
  assert.deepEqual(await stored(), { title: draft, severity: "Warn" });
});

test("after a transfer and rejection only the replacement and final reviewer repeat their work", async t => {
  const applicant = await enterInbox(t, "shiftowner");
  const original = await enterInbox(t, "firstchecker");
  const replacement = await enterInbox(t, "reliefchecker");
  const last = await enterInbox(t, "secondchecker");
  await repeatReview(t, applicant, original, replacement, last, inbox);
});

test("two reviewers open their own tasks and the applicant receives progress before completion", async t => {
  const applicant = await enterInbox(t, "applicant");
  const first = await enterInbox(t, "foreman");
  const last = await enterInbox(t, "controller");
  const name = "冷库设备采购";
  const { id, detail } = await startApproval(applicant, name, [
    { name: "仓储初审", auditUserId: first.id }, { name: "财务终审", auditUserId: last.id },
  ]);
  const pending = page => approvalTask(page, name);
  await pending(first.page).waitFor();
  assert.equal((await receipts(last)).unread.totalCount, 0);
  async function approve(reviewer, step, opinion) {
    const page = reviewer.page;
    await pending(page).click();
    await page.waitForURL(app.baseURL + detail);
    await page.getByText("当前节点 " + step, { exact: true }).waitFor();
    await page.getByText("未读消息 (0)", { exact: true }).waitFor();
    const seen = await receipts(reviewer);
    assert.equal(seen.unread.totalCount, 0);
    assert.equal(seen.read.totalCount, 1);
    assert.ok(seen.read.items[0].title.includes(name));
    await button(page, "通过").click();
    await confirmOpinion(page, opinion);
  }
  async function saved() {
    const { approvalFlowById } = await applicant.graphql(`query($id: String!) {
      approvalFlowById(id: $id) {
        status nodes { name auditUserId approvalComment } activeNode { auditUserId }
      }
    }`, { id });
    return approvalFlowById;
  }

  const progress = applicant.page.getByRole("row").filter({ hasText: "仓储初审 已通过, 流程仍在办理中" });
  const completed = applicant.page.getByRole("row").filter({ hasText: name + " 审批完成" });
  await approve(first, "仓储初审", "已核对入库需求");
  await progress.waitFor();
  await pending(last.page).waitFor();
  const midway = await saved();
  assert.equal(midway.status, "Processing");
  assert.equal(midway.activeNode.auditUserId, last.id);
  assert.equal((await receipts(applicant)).unread.totalCount, 1);
  assert.equal(await completed.count(), 0);

  await approve(last, "财务终审", "预算已落实");
  await completed.waitFor();
  await reload(applicant.page);
  await progress.waitFor();
  await completed.waitFor();
  assert.equal((await receipts(applicant)).unread.totalCount, 2);
  const finished = await saved();
  assert.equal(finished.status, "Finished");
  assert.deepEqual(finished.nodes, [
    { name: "仓储初审", auditUserId: first.id, approvalComment: "已核对入库需求" },
    { name: "财务终审", auditUserId: last.id, approvalComment: "预算已落实" },
  ]);
  await completed.getByText("去处理", { exact: true }).click();
  await applicant.page.waitForURL(app.baseURL + detail);
  await applicant.page.getByText("已审批", { exact: true }).waitFor();
  await applicant.page.getByText("未读消息 (1)", { exact: true }).waitFor();
  await reload(applicant.page);
  await applicant.page.getByText("已审批", { exact: true }).waitFor();
  const inboxAfterReview = await receipts(applicant);
  assert.equal(inboxAfterReview.read.totalCount, 1);
  assert.match(inboxAfterReview.read.items[0].title, /冷库设备采购 审批完成/);
  assert.equal(inboxAfterReview.unread.totalCount, 1);
  assert.match(inboxAfterReview.unread.items[0].title, /仓储初审 已通过, 流程仍在办理中/);
  for (const [i, node] of finished.nodes.entries()) {
    await button(applicant.page, (i + 1) + ". " + node.name).click();
    await applicant.page.getByText(node.approvalComment, { exact: true }).waitFor();
  }
  assert.equal(await button(applicant.page, "通过").count(), 0);
});

test("a recall opened before the latest dispatch must refresh and reselect its recipient", async t => {
  const page = await openPage(t, app);
  await page.goto("/messaging/admin");
  const scheduler = await signIn(page, "scheduler");
  const worker = await enterInbox(t, "dockworker");
  const title = "码头改期通知";
  const { send } = await prepareNotice(scheduler, worker, title);
  await send();
  await row(worker.page, title).waitFor();
  await reload(page);
  await row(page, title).getByText("撤回分发", { exact: true }).click();
  const form = page.getByRole("dialog").filter({ hasText: "撤回消息分发" });
  await chooseRecipient(page, "dockworker");
  await conflictAfterSend(page, "deleteMessageDistributions", button(form, "撤回分发"), send);

  const review = page.getByRole("dialog").filter({ hasText: "数据已发生变化" });
  await review.waitFor();
  const before = await receipts(worker);
  assert.deepEqual(before.unread.items.map(item => item.title), [title]);
  assert.equal(before.read.totalCount, 0);
  await button(review, "刷新数据").click();
  await review.waitFor({ state: "hidden" });
  await form.getByText("选择用户", { exact: true }).waitFor();
  assert.equal(await form.getByText("dockworker", { exact: true }).count(), 0);
  assert.equal((await receipts(worker)).unread.totalCount, 1);
  await chooseRecipient(page, "dockworker");
  await button(form, "撤回分发").click();
  await page.getByText("撤回成功", { exact: true }).waitFor();
  await row(worker.page, title).waitFor({ state: "hidden" });
  await reload(worker.page);
  await worker.page.getByText("未读消息 (0)", { exact: true }).waitFor();
  const final = await receipts(worker);
  assert.equal(final.unread.totalCount, 0);
  assert.equal(final.read.totalCount, 0);
});

test("a personal favorite reopens the right approval and stays private to the owner", async t => {
  const buyer = await enterInbox(t, "buyer");
  const auditor = await enterInbox(t, "auditor");
  const { page } = buyer;
  const name = "物流仓月度对账";
  const { id, detail } = await startApproval(buyer, name, [{ name: "核账", auditUserId: auditor.id }]);
  const favorites = async actor => (await actor.graphql(`query {
    favorites(entityType: ApprovalFlow, skip: 0, take: 10) {
      totalCount items { entityId displayValue detailUrl }
    }
  }`)).favorites;
  await page.getByRole("link", { name: "审批事项", exact: true }).click();
  await row(page, name).getByRole("link", { name, exact: true }).click();
  await page.waitForURL(app.baseURL + detail);
  await button(page, "收藏").click();
  await button(page, "已收藏").waitFor();
  await page.getByRole("link", { name: "个人中心" }).click();
  const link = page.getByRole("link", { name, exact: true });
  await link.waitFor();
  await reload(page);
  await link.waitFor();
  assert.deepEqual(await favorites(buyer), {
    totalCount: 1,
    items: [{ entityId: id, displayValue: name, detailUrl: detail }],
  });

  await revisit(auditor.page, detail);
  await button(auditor.page, "通过").waitFor();
  await button(auditor.page, "收藏").waitFor();
  assert.equal((await favorites(auditor)).totalCount, 0);

  await link.click();
  await page.waitForURL(app.baseURL + detail);
  await button(page, "已收藏").click();
  await button(page, "收藏").waitFor();
  await page.getByRole("link", { name: "个人中心" }).click();
  await page.getByText("暂无收藏", { exact: true }).waitFor();
  await reload(page);
  await page.getByText("暂无收藏", { exact: true }).waitFor();
  assert.equal(await link.count(), 0);
  assert.equal((await favorites(buyer)).totalCount, 0);
});

test("revoking the current profile session closes remembered access until a fresh sign-in", async t => {
  const page = await openPage(t, app);
  await page.goto(inbox);
  await signIn(page, "courier");
  const title = "配送路线调整";
  await row(page, title).waitFor();
  await page.getByRole("link", { name: "个人中心" }).click();
  const current = page.getByRole("row").filter({ hasText: "当前" });
  const revoke = button(current, "撤销");
  const confirm = page.getByText("撤销后需要重新登录, 确定继续吗?", { exact: true });
  await revoke.click();
  await confirm.waitFor();
  await button(page, /取\s*消/).click();
  await confirm.waitFor({ state: "hidden" });
  await reload(page);
  await row(page, title).waitFor();
  await revoke.click();
  await confirm.waitFor();
  let prematureLogins = 0;
  const checkLogin = request => {
    if (new URL(request.url()).pathname === "/graphql/passwordLoginCaptchaRequired") prematureLogins++;
  };
  // The sign-out navigation can discard the browser's copy of the response body.
  const isRevoke = url => url.origin === app.baseURL && url.pathname === "/graphql/revokeMySession";
  let receipt;
  await page.route(isRevoke, async route => {
    receipt = await route.fetch({ maxRedirects: 0 });
    await route.fulfill({ response: receipt });
  }, { times: 1 });
  page.on("request", checkLogin);
  const [response, signOut] = await Promise.all([
    page.waitForResponse(r => isRevoke(new URL(r.url()))),
    page.waitForRequest(r => r.isNavigationRequest() && new URL(r.url()).pathname === "/idsvr/endsession"),
    page.waitForResponse(r => r.request().isNavigationRequest() && new URL(r.url()).pathname === "/authentication/login"),
    button(page, /确\s*定/).click(),
  ]);
  page.off("request", checkLogin);
  assert.equal(response.status(), 200);
  assert.equal(receipt.status(), 200);
  const revoked = await receipt.json();
  assert.equal(revoked.errors, undefined);
  assert.equal(revoked.data?.revokeMySession, true);
  assert.equal(new URL(signOut.url()).searchParams.get("client_id"), "geex_browser");
  assert.equal(prematureLogins, 0, "The revoked document must not start the login form");
  await page.waitForURL("**/authentication/login");
  await button(page, "登录系统").waitFor();
  const next = await page.context().newPage();
  await next.goto(inbox);
  await next.waitForURL("**/authentication/login?*");
  await button(next, "登录系统").waitFor();
  assert.equal(await row(next, title).count(), 0);
  await signIn(next, "courier");
  await row(next, title).waitFor();
});

test("the reviewer can approve only after both consulted departments have replied", async t => {
  const requester = await enterInbox(t, "requester");
  const supervisor = await enterInbox(t, "supervisor");
  const quality = await enterInbox(t, "quality");
  const finance = await enterInbox(t, "finance");
  const name = "冷链设备到货结算";
  const question = "请分别核对验收和付款条件";
  const inspection = "试运行合格";
  const settlement = "发票已核对";
  const { id, detail } = await startApproval(requester, name, [{ name: "结算审批", auditUserId: supervisor.id }]);
  const { page } = supervisor;
  const approve = button(page, "通过");
  await approvalTask(page, name).click();
  await page.waitForURL(app.baseURL + detail);
  await button(page, "征询").click();
  const dialog = page.getByRole("dialog");
  for (const recipient of ["quality", "finance"]) {
    const search = dialog.locator("input");
    await search.click();
    await search.fill(recipient);
    await page.getByTitle(recipient, { exact: true }).click();
  }
  await dialog.getByText("征询", { exact: true }).click();
  await confirmOpinion(page, question);
  const waiting = page.getByText("全部征询对象回复后, 当前节点审批人继续审批.", { exact: true });
  await waiting.waitFor();
  assert.equal(await approve.isDisabled(), true);

  async function reply({ page: recipient }, answer) {
    await approvalTask(recipient, name).click();
    await recipient.waitForURL(app.baseURL + detail);
    await recipient.getByText(question, { exact: true }).first().waitFor();
    const respond = button(recipient, "回复征询");
    await respond.click();
    await confirmOpinion(recipient, answer);
    await reload(recipient);
    await recipient.getByText(answer).waitFor();
    assert.equal(await respond.count(), 0);
    assert.equal(await button(recipient, "通过").count(), 0);
  }

  await reply(quality, inspection);
  await reload(page);
  await page.getByText(inspection).waitFor();
  await waiting.waitFor();
  assert.equal(await approve.isDisabled(), true);
  assert.equal((await receipts(requester)).unread.totalCount, 0);

  await reply(finance, settlement);
  await reload(page);
  await page.getByText(settlement).waitFor();
  await approve.click();
  await confirmOpinion(page, "验收及发票齐全, 同意结算");
  await requester.page.getByRole("row").filter({ hasText: name + " 审批完成" }).waitFor();
  const { approvalFlowById } = await requester.graphql(`query($id: String!) {
    approvalFlowById(id: $id) { status nodes { consultations { userId message reply } } }
  }`, { id });
  assert.equal(approvalFlowById.status, "Finished");
  const responses = approvalFlowById.nodes[0].consultations;
  assert.equal(responses.length, 2);
  for (const [actor, answer] of [[quality, inspection], [finance, settlement]]) {
    assert.deepEqual(responses.find(item => item.userId === actor.id), { userId: actor.id, message: question, reply: answer });
  }
});

test("an automatic link resumes the private shift without signing another tab in", async t => {
  const page = await startPrivateShift(t);

  // Wait for the return from the issuer. Startup also strips the flag before the browser leaves.
  const target = inbox + "?code=handover&state=night#pending";
  await Promise.all([
    page.waitForResponse(r => {
      const url = new URL(r.url());
      return r.request().isNavigationRequest() && url.pathname === "/authentication/login" && url.searchParams.has("state");
    }),
    revisit(page, inbox + "?_autoLogin=1&code=handover&state=night#pending"),
  ]);
  await page.waitForURL(app.baseURL + target);
  await row(page, "交接班安排").waitFor();
  await reload(page);
  await row(page, "交接班安排").waitFor();
  assert.equal(page.url(), app.baseURL + target);
  const other = await page.context().newPage();
  await other.goto(target);
  await button(other, "登录系统").waitFor();
  assert.equal(await row(other, "交接班安排").count(), 0);
});

test("retrying a tenant link after an outage opens the intended warehouse and business filter", async t => {
  const page = await openPage(t, app);
  const target = inbox + "?code=arrival&state=open#east";
  let challenged = false;
  let loginPolicyRequests = 0;
  page.on("request", request => {
    if (new URL(request.url()).pathname === "/idsvr/authorize") challenged = true;
    if (new URL(request.url()).pathname === "/graphql/passwordLoginCaptchaRequired") loginPolicyRequests++;
  });
  await page.route("**/graphql/checkTenant*", route => failRequest(route), { times: 1 });
  await page.goto(inbox + "?__tenant=east&_autoLogin=1&code=arrival&state=open#east");
  const warning = page.getByRole("heading", { name: "暂时无法确认租户" });
  await warning.waitFor();
  assert.equal(new URL(page.url()).pathname, "/authentication/login");
  await reload(page);
  await warning.waitFor();
  await page.getByText("east", { exact: true }).waitFor();
  assert.equal(challenged, false);
  assert.equal(await button(page, "登录系统").count(), 0);

  await button(page, /重\s*试/).click();
  await page.waitForURL(url => url.pathname === "/authentication/login" && url.searchParams.get("redirect_uri") === target);
  await page.getByText("east", { exact: true }).waitFor();
  assert.equal(challenged, true);
  await button(page, "登录系统").waitFor();
  await waitForQueries(page);
  assert.equal(loginPolicyRequests, 1, "Only the issuer's return page may start password sign-in");
  await signIn(page, "reader");
  await row(page, "东仓到货通知").waitFor();
  assert.equal(page.url(), app.baseURL + target);
  await reload(page);
  await row(page, "东仓到货通知").waitFor();
  assert.equal(page.url(), app.baseURL + target);
  assert.equal(await row(page, "仓库盘点通知").count(), 0);
});

test("a live resend removes only the replaced delivery from a pending read selection", async t => {
  const page = await openPage(t, app);
  await page.goto(inbox);
  const receiver = await signIn(page, "receiver");
  const original = row(page, "入库清单");
  await original.waitFor();
  const shipper = await enterInbox(t, "shipper");
  const notice = await prepareNotice(shipper, receiver, "卸货时段调整");
  await notice.send();
  const revised = row(page, "卸货时段调整");
  await revised.getByRole("checkbox").check();
  await original.getByRole("checkbox").check();
  await page.getByText("已选择 2 项", { exact: true }).waitFor();

  await notice.send();
  await page.getByText("已选择 1 项", { exact: true }).waitFor();
  assert.equal(await original.getByRole("checkbox").isChecked(), true);
  assert.equal(await revised.getByRole("checkbox").isChecked(), false);
  await acknowledge(page);
  await reload(page);
  await revised.waitFor();
  assert.equal(await original.count(), 0);
  const saved = await receipts(receiver);
  assert.deepEqual(saved.read.items.map(item => item.title), ["入库清单"]);
  assert.deepEqual(saved.unread.items.map(item => item.id), [notice.id]);
});

test("an approval export follows the applied filter and excludes arrivals after selection", async t => {
  const applicant = await enterInbox(t, "requestclerk");
  const reviewer = await enterInbox(t, "warehouselead");
  const page = applicant.page;
  const submit = name => startApproval(applicant, name, [{ name: "收货复核", auditUserId: reviewer.id }]);
  const requested = ["北区收货", "北区补货"];
  for (const name of [...requested, "南区收货"]) await submit(name);
  await startApproval(reviewer, "北区盘点", [{ name: "盘点复核", auditUserId: applicant.id }]);
  await revisit(page, `/approval-flows/inbox?ps=2&activeAuditUserId=${encodeURIComponent(reviewer.id)}`);
  await row(page, "南区收货").waitFor();
  assert.equal(await row(page, "北区盘点").count(), 0);
  await button(page, "全选").click();
  await page.getByText("已跨页选择 3 项", { exact: true }).waitFor();

  const filter = page.getByPlaceholder("名称", { exact: true });
  await filter.fill("北区");
  await page.getByText("已跨页选择 3 项", { exact: true }).waitFor();
  await button(page, /查\s*询/).click();
  await row(page, "南区收货").waitFor({ state: "hidden" });
  await page.getByText("已选择 0 项", { exact: true }).waitFor();
  for (const name of requested) await row(page, name).waitFor();
  await button(page, "全选").click();
  await page.getByText("已选择 2 项", { exact: true }).waitFor();

  await submit("北区加急");
  await button(page, "刷新").click();
  await row(page, "北区加急").waitFor();
  await page.getByText("已跨页选择 2 项", { exact: true }).waitFor();
  assert.equal(await row(page, "北区加急").getByRole("checkbox").isChecked(), false);
  const [file] = await Promise.all([page.waitForEvent("download"), button(page, "导出").click()]);
  if (process.env.GEEX_BROWSER_EVIDENCE) await file.saveAs(join(process.env.GEEX_BROWSER_EVIDENCE, "approvals.xlsx"));
  const book = xlsx.readFile(await file.path());
  const rows = xlsx.utils.sheet_to_json(book.Sheets[book.SheetNames[0]]);
  assert.deepEqual(rows.map(item => item["名称"]).sort(), [...requested].sort());
  assert.ok(rows.every(item => item["状态"] === "待审批" && item["进度"] === "0%"));

  await reload(page);
  await row(page, "北区加急").waitFor();
  assert.equal(await filter.inputValue(), "北区");
  assert.equal(await row(page, "北区盘点").count(), 0);
  await page.getByText("已选择 0 项", { exact: true }).waitFor();
  await page.getByText("2", { exact: true }).click();
  await row(page, requested[0]).waitFor();
  assert.equal(await row(page, "南区收货").count(), 0);
});

test("retrying an approval after losing its receipt keeps one task and the submitted attachment", async t => {
  const applicant = await enterInbox(t, "receivingagent");
  const reviewer = await enterInbox(t, "qualitylead");
  const template = "到货凭据复核";
  const name = "冷柜到货验收";
  const file = { name: "温度记录.csv", mimeType: "text/csv", buffer: Buffer.from("批次,温度\nWH-301,-18\n") };
  const { page, wizard, title, attachment, submit } = await prepareInspection(applicant, reviewer, template, name, file);
  const path = "/graphql/createApprovalFlow";
  const [first, data] = await Promise.all([
    page.waitForRequest(request => new URL(request.url()).pathname === path),
    loseReceipt(page, path, submit),
  ]);
  const submitted = first.postDataJSON().variables.request;
  assert.ok(submitted.requestNo);
  assert.equal(submitted.formValues.find(field => field.key === "record").values.length, 1);
  const flow = data.createApprovalFlow;
  assert.ok(flow.id);
  assert.equal(flow.name, name);
  await approvalTask(reviewer.page, name).waitFor();
  const original = (await receipts(reviewer)).unread;
  assert.equal(original.totalCount, 1);
  assert.equal(await title.inputValue(), name);
  await attachment.waitFor();
  assert.equal(await title.isEditable(), false);
  assert.equal(await wizard.locator("textarea[formControlName=description]").isEditable(), false);
  assert.equal(await button(wizard, "上一步").isDisabled(), true);
  assert.equal(await button(wizard, "选择文件").isVisible(), false);
  const [retry] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === path), submit.click(),
  ]);
  assert.deepEqual(retry.request().postDataJSON().variables.request, submitted);
  assert.equal((await retry.json()).data.createApprovalFlow.id, flow.id);
  await wizard.getByText("审批流程已创建", { exact: true }).waitFor();
  await button(wizard, /完\s*成/).click();
  await wizard.waitFor({ state: "hidden" });
  await row(page, name).waitFor();
  await reload(page);
  await row(page, name).waitFor();
  const { approvalFlow } = await applicant.graphql(`query($name: String!) {
    approvalFlow(filter: { name: { eq: $name } }) { totalCount items { id } }
  }`, { name });
  assert.equal(approvalFlow.totalCount, 1);
  assert.deepEqual(approvalFlow.items.map(item => item.id), [flow.id]);

  await reload(reviewer.page);
  const pending = approvalTask(reviewer.page, name);
  await pending.waitFor();
  assert.deepEqual((await receipts(reviewer)).unread, original);
  await pending.click();
  await reviewer.page.waitForURL(app.baseURL + "/approval-flows/inbox/" + flow.id);
  const link = reviewer.page.getByRole("link", { name: file.name });
  await link.waitFor();
  await reviewer.page.getByText("未读消息 (0)", { exact: true }).waitFor();
  await reload(reviewer.page);
  await link.waitFor();
  const href = await link.getAttribute("href");
  assert.ok(href);
  assert.equal(new URL(href, app.baseURL).origin, app.baseURL);
  const downloaded = await reviewer.page.request.get(href);
  assert.equal(downloaded.status(), 200);
  assert.deepEqual(await downloaded.body(), file.buffer);
});

test("disabling a reviewer blocks the old session and download while preserving the original approval", async t => {
  const applicant = await enterInbox(t, "handoverowner");
  const reviewer = await enterInbox(t, "handoverclerk");
  const name = "交班冷链复核";
  const file = { name: "交接凭据.csv", mimeType: "text/csv", buffer: Buffer.from("批次,温度\nWH-906,-21\n") };
  const { wizard, submit } = await prepareInspection(applicant, reviewer, "交班查验", name, file);
  const [receipt] = await Promise.all([
    applicant.page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/createApprovalFlow"),
    submit.click(),
  ]);
  const { id } = (await receipt.json()).data.createApprovalFlow;
  await wizard.getByText("审批流程已创建", { exact: true }).waitFor();
  await button(wizard, /完\s*成/).click();
  await approvalTask(reviewer.page, name).click();
  const detail = "/approval-flows/inbox/" + id;
  await reviewer.page.waitForURL(app.baseURL + detail);
  const link = reviewer.page.getByRole("link", { name: file.name });
  const href = await link.getAttribute("href");
  assert.ok(href);
  assert.equal(new URL(href, app.baseURL).origin, app.baseURL);
  const download = await reviewer.page.request.get(href);
  assert.equal(download.status(), 200);
  assert.deepEqual(await download.body(), file.buffer);
  await button(reviewer.page, "通过").waitFor();

  async function readFlow() {
    const { approvalFlowById } = await applicant.graphql(`query($id: String!) {
      approvalFlowById(id: $id) { status revision activeNode { id auditUserId } nodes { auditUserId approvalComment } }
    }`, { id });
    return approvalFlowById;
  }
  const pending = await readFlow();
  assert.equal(pending.activeNode.auditUserId, reviewer.id);
  const list = "/identity/user?username=handoverclerk";
  const manager = await visit(t, "peopleops", list);
  await changeAvailability(manager, reviewer.id, false);

  async function oldSessionIsInvalid() {
    const response = await reviewer.execute(`mutation($request: ApproveApprovalFlowNodeRequest!) {
      approveApprovalFlowNode(request: $request) { id }
    }`, { request: { nodeId: pending.activeNode.id, revision: pending.revision, message: "原会话" } }, 401);
    assert.ok(response.errors?.length);
    assert.equal((await reviewer.page.request.get(href, { maxRedirects: 0 })).status(), 401);
    assert.deepEqual(await readFlow(), pending);
  }
  await oldSessionIsInvalid();
  await revisit(manager.page, list);
  await changeAvailability(manager, reviewer.id, true);
  await oldSessionIsInvalid();

  const fresh = await visit(t, "handoverclerk", detail);
  assert.equal(fresh.id, reviewer.id);
  await fresh.page.getByRole("link", { name: file.name }).waitFor();
  assert.deepEqual(await (await fresh.page.request.get(href)).body(), file.buffer);
  await button(fresh.page, "通过").click();
  await confirmOpinion(fresh.page, "复岗后核实交班凭据");
  const finished = await readFlow();
  assert.equal(finished.status, "Finished");
  assert.deepEqual(finished.nodes, [{ auditUserId: reviewer.id, approvalComment: "复岗后核实交班凭据" }]);
  t.diagnostic(JSON.stringify({ id, reviewer: reviewer.id, pending: pending.status, finished: finished.status }));
});

test("a cashier recovers a lost refund receipt after reloading without refunding twice", async t => {
  await recoverRefund(t, await visit(t, "cashier", "/payments"));
});

test("two cashiers review the live balance change before issuing a second refund", async t => {
  await concurrentRefund(t, await visit(t, "cashier", "/payments"), await visit(t, "cashiertwo", "/payments"), "live");
});

test("a cashier who missed the payment update must review the conflict before refunding", async t => {
  await concurrentRefund(t, await visit(t, "cashier", "/payments"), await visit(t, "cashiertwo", "/payments"), "missed");
});

test("a late charge on a closed payment stays on hold until the reviewer confirms it", async t => {
  await reviewLatePayment(t, await visit(t, "paydesk", "/payments"), await visit(t, "payreview", "/payments"));
});

test("a reconnected observer can download the tracked backup and sees its archive expire", async t => {
  const observer = await openPage(t, app);
  const connection = await watchBackups(observer);
  await observer.goto("/backups");
  await signIn(observer, "observer");
  const operator = await visit(t, "archivist", "/backups");
  await backupAndExpire(t, app, operator, observer, connection);
});

test("opening a tenant and reviewing a changed roster before suspension preserves the new site and expires old sessions", async t => {
  const host = await visit(t, "siteops", "/multi-tenant");
  await openSite(host, app.password);
  const peer = await app.peer(t);
  const signInAgain = () => visit(t, "hubmanager", "/identity/org?__tenant=coldhub", peer);
  await suspendAndReopen(t, host, await signInAgain(), signInAgain);
});

test("another instance rejects the previewed transfer until the tenant grants it again", async t => {
  const peer = await app.peer(t);
  const path = inbox + "?__tenant=dispatch";
  const host = await visit(t, "tenantmanager", inbox);
  const admin = await visit(t, "rosteradmin", path);
  const supervisor = await visit(t, "shiftlead", path, peer);
  await transferAfterRevocation(t, host, admin, supervisor);
});

test("rechecking the workbook after an organization is replaced imports both new employees into the reviewed roster", async t => {
  const hr = await visit(t, "onboarding", "/identity/user?username=intake");
  const planner = await visit(t, "planner", inbox);
  const created = await importEmployees(t, hr, planner, xlsx, app.password);
  for (const { id, username } of created) {
    const account = await visit(t, username, inbox);
    assert.equal(account.id, id);
  }
});

test("tenant captcha inheritance follows the settings editor and preserves the requested inbox", async t => {
  const editor = await visit(t, "policyeditor", inbox);
  await inheritCaptcha(t, app, editor, signIn);
});

test("login policy outage keeps password submission gated until an image is provided", async t => {
  await policyUnavailable(t, app, false);
});

test("account link policy outage keeps password submission gated until an image is provided", async t => {
  await policyUnavailable(t, app, true);
});

test("WeChat sign-in returns to the requested inbox until the owner unlinks that identity", async t => {
  await linkAndRemove(t, app, visit);
});

test("a failed organization rename keeps the draft and reports the write failure", async t => {
  const { page } = await visit(t, "rosteradmin", "/identity/org?__tenant=dispatch");
  await failRename(page);
});

test("a saved organization rename survives a cache outage and refreshes the member filter without another save", async t => {
  const member = await visit(t, "returnsclerk", inbox + "?__tenant=dispatch", await app.peer(t));
  const { page } = await visit(t, "rosteradmin", "/identity/org?__tenant=dispatch");
  await recoverRename(t, page, member);
});

test("deleting a branch requires reviewing a newly opened dock and preserves the neighboring branch", async t => {
  const coordinator = await visit(t, "dockplanner", inbox, await app.peer(t));
  await retireBranch(t, coordinator, () => visit(t, "planner", "/identity/org"));
});

test("a removed recipient blocks the entire dispatch until the sender refreshes and reselects", async t => {
  const username = "leaver" + crypto.randomUUID().slice(0, 8);
  const admin = await visit(t, "rosteradmin", "/identity/user?__tenant=dispatch&username=" + username);
  const { createUser } = await admin.graphql(`mutation($request: CreateUserRequest!) {
    createUser(request: $request) { ... on User { id } }
  }`, { request: { username, password: crypto.randomUUID().replaceAll("-", ""), isEnable: true, roleIds: [], organizations: [] } });
  await reload(admin.page);
  const entry = row(admin.page, username);
  await entry.waitFor();

  const author = await visit(t, "shiftlead", "/messaging/admin?__tenant=dispatch");
  const receiver = await visit(t, "returnsclerk", inbox + "?__tenant=dispatch");
  await receiver.page.getByText("未读消息 (0)", { exact: true }).waitFor();
  async function candidates() {
    const { usersCache } = await author.graphql(`query {
      usersCache { ... on User { id username tenantCode revision } }
    }`);
    assert.ok(usersCache.some(user => user.id === receiver.id && user.tenantCode === "dispatch"));
    return usersCache;
  }
  const staff = (await candidates()).find(user => user.id === createUser.id);
  assert.ok(staff?.revision);
  assert.equal(staff.username, username);
  assert.equal(staff.tenantCode, "dispatch");

  const title = "装箱交接时间调整";
  const { id } = await prepareNotice(author, receiver, title);
  async function readBack() {
    const { messages } = await author.graphql(`query($id: String!) {
      messages(filter: { id: { eq: $id } }) { items { id title revision toUserIds } }
    }`, { id });
    assert.equal(messages.items.length, 1);
    const { read, unread } = await receipts(receiver);
    return {
      ...messages.items[0],
      read: read.items.filter(item => item.id === id).length,
      unread: unread.items.filter(item => item.id === id).length,
    };
  }
  const before = await readBack();
  const { revision } = before;
  assert.ok(revision);
  assert.deepEqual(before, { id, title, revision, toUserIds: [], read: 0, unread: 0 });

  const { page } = author;
  await reload(page);
  await row(page, title).getByText("发送", { exact: true }).click();
  const form = page.getByRole("dialog").filter({ hasText: "发送消息" });
  const selected = ["returnsclerk", username];
  for (const name of selected) await chooseRecipient(page, name);
  await waitForQueries(page);
  for (const name of selected) await form.getByText(name, { exact: true }).waitFor();

  await entry.getByText("删除", { exact: true }).click();
  const confirm = admin.page.getByRole("dialog").filter({ hasText: '确认删除用户"' + username + '"?' });
  const [deletion] = await Promise.all([
    admin.page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/deleteUser"),
    button(confirm, /^(确\s*[定认]|OK)$/i).click(),
  ]);
  assert.deepEqual(deletion.request().postDataJSON().variables.targets, [{ id: staff.id, revision: staff.revision }]);
  assert.equal(deletion.status(), 200);
  const deleted = await deletion.json();
  assert.equal(deleted.errors, undefined);
  assert.equal(deleted.data.deleteUser, true);
  await entry.waitFor({ state: "hidden" });
  assert.ok(!(await candidates()).some(user => user.id === staff.id));
  assert.deepEqual(await readBack(), before);

  const sends = [];
  const isSend = request => new URL(request.url()).pathname === "/graphql/sendMessage";
  page.on("request", request => {
    if (isSend(request)) sends.push(request.postDataJSON().variables.request);
  });
  const send = button(form, "发送");
  const success = page.getByText("发送成功", { exact: true });
  const [rejected] = await Promise.all([page.waitForResponse(isSend), send.click()]);
  assert.equal(rejected.status(), 409);
  await page.getByText(/收件人.*变化.*未发送.*刷新.*重新选择/).first().waitFor();
  const failure = await rejected.json();
  assert.equal(failure.errors.length, 1);
  const { path, extensions } = failure.errors[0];
  assert.deepEqual(path, ["sendMessage"]);
  assert.equal(extensions.code, "Conflict");
  assert.equal(extensions.reason, "SelectionChanged");
  assert.equal(extensions.field, "toUserIds");
  assert.deepEqual(sends, [{ messageId: id, revision, toUserIds: [receiver.id, staff.id] }]);
  assert.deepEqual(await readBack(), before);

  const review = page.getByRole("dialog").filter({ hasText: "数据已发生变化" });
  await button(review, "暂不刷新").click();
  await review.waitFor({ state: "hidden" });
  await form.getByText(title, { exact: true }).waitFor();
  for (const name of selected) await form.getByText(name, { exact: true }).waitFor();
  await send.click();
  await button(review, "刷新数据").click();
  await review.waitFor({ state: "hidden" });
  await form.getByText("选择用户", { exact: true }).waitFor();
  for (const name of selected) assert.equal(await form.getByText(name, { exact: true }).count(), 0);
  await waitForQueries(page);
  assert.equal(sends.length, 1);
  assert.equal(await success.count(), 0);
  assert.deepEqual(await readBack(), before);

  const input = form.getByRole("textbox");
  const [refresh] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === "/graphql/usersCache"),
    input.click(),
  ]);
  const options = await refresh.json();
  assert.equal(options.errors, undefined);
  assert.ok(options.data.usersCache.some(user => user.id === receiver.id));
  assert.ok(!options.data.usersCache.some(user => user.id === staff.id));
  await waitForQueries(page);
  const active = page.getByTitle("returnsclerk", { exact: true });
  await active.waitFor();
  assert.equal(await page.getByTitle(username, { exact: true }).count(), 0);
  await active.click();
  await input.press("Escape");
  const [sent] = await Promise.all([page.waitForResponse(isSend), send.click()]);
  assert.equal(sent.status(), 200);
  const result = await sent.json();
  assert.equal(result.errors, undefined);
  assert.equal(result.data.sendMessage, true);
  await success.waitFor();
  assert.deepEqual(sends[1], { messageId: id, revision, toUserIds: [receiver.id] });

  const notice = row(receiver.page, title);
  await notice.waitFor();
  await reload(receiver.page);
  await notice.waitFor();
  await waitForQueries(receiver.page);
  const saved = await readBack();
  assert.notEqual(saved.revision, revision);
  assert.deepEqual(saved, { ...before, revision: saved.revision, toUserIds: [receiver.id], unread: 1 });
  await notice.getByRole("checkbox").check();
  await acknowledge(receiver.page);
  await reload(receiver.page);
  await receiver.page.getByText("未读消息 (0)", { exact: true }).waitFor();
  assert.equal(await notice.count(), 0);
  assert.deepEqual(await readBack(), { ...saved, read: 1, unread: 0 });
  assert.equal(sends.length, 2);
});
