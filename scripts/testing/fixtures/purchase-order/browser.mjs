import assert from "node:assert/strict";
import { revisionConflictMessage } from "./assertions.mjs";

async function verifyEditSpacing(page) {
  const heading = page.locator("edit-page-layout geex-page-header");
  assert.equal(await heading.locator("h1 .geex-page-title").innerText(), "新建采购订单");
  const back = heading.getByRole("button", { name: "返回", exact: true });
  const footer = page.locator("edit-page-layout footer-toolbar");
  const save = footer.getByRole("button", { name: "保存", exact: true });
  const cancel = footer.getByRole("button", { name: "取消", exact: true });
  await back.waitFor();
  await save.waitFor();
  await cancel.waitFor();
  const [toolbar, primary, secondary] = await Promise.all([footer, save, cancel].map(control => control.boundingBox()));
  const viewport = await page.evaluate(() => ({ width: document.documentElement.clientWidth, height: window.innerHeight }));
  assert.ok(Math.abs(toolbar.y + toolbar.height - viewport.height) <= 1, "操作栏应固定在视口底部");
  assert.ok(primary.x + primary.width < secondary.x && Math.abs(primary.y - secondary.y) <= 1);
  assert.ok(Math.abs(secondary.x + secondary.width - viewport.width) <= 24, "保存和取消应靠右排列");
  assert.equal(await cancel.isEnabled(), true);
  const backBox = await back.boundingBox();
  const titleBox = await heading.locator("h1").boundingBox();
  assert.ok(backBox.x >= titleBox.x + titleBox.width);
  assert.ok(Math.abs(backBox.y - titleBox.y) <= 1);
  const edges = await page.locator("edit-page-layout .ant-card-body").first().evaluate(body => {
    const rect = selector => body.querySelector(selector).getBoundingClientRect();
    const form = rect("form");
    const table = rect("nz-table");
    const label = rect("nz-form-label");
    const supplier = rect('[formControlName="supplierId"]');
    const note = rect('[formControlName="note"]');
    const add = [...body.querySelectorAll("button")].find(button => button.textContent.trim() === "添加明细");
    return {
      left: label.left - form.left,
      right: [supplier.right, note.right, table.right].map(x => form.right - x),
      gap: add.getBoundingClientRect().top - table.bottom,
    };
  });
  assert.ok(Math.abs(edges.left) <= 1, "采购单号应贴齐卡片内容左边缘");
  assert.ok(edges.right.every(offset => Math.abs(offset) <= 1), "供应商/备注/明细表右边缘应对齐");
  assert.ok(Math.abs(edges.gap - 8) <= 1, "明细表与添加按钮间距应为 8px");
  const details = page.locator("edit-page-layout nz-table");
  const headers = await details.locator("thead th").evaluateAll(cells => cells.map(cell => getComputedStyle(cell).textAlign));
  assert.deepEqual(headers, Array(5).fill("center"));
  const geometry = await details.evaluate(root => {
    const viewport = root.querySelector(".ant-table-content");
    const table = viewport.querySelector("table");
    const singleLine = [...table.querySelectorAll("thead th")].every(cell => {
      const range = document.createRange();
      range.selectNodeContents(cell);
      return new Set([...range.getClientRects()].filter(r => r.width).map(r => Math.round(r.top))).size <= 1;
    });
    return { viewport: viewport.clientWidth, table: table.offsetWidth, singleLine };
  });
  assert.ok(Math.abs(geometry.table - Math.max(780, geometry.viewport)) <= 1);
  assert.ok(geometry.singleLine, "采购明细应单行展示表头");
  const cells = await details.locator("tbody tr").filter({ has: page.locator("input") }).first().locator("td").evaluateAll(row =>
    row.map(cell => getComputedStyle(cell.querySelector("input") ?? cell).textAlign));
  assert.deepEqual(cells.slice(1), ["right", "right", "right", "center"]);
}

async function verifyProductTitle(page) {
  const product = page.getByLabel("品名", { exact: true }).first();
  await product.scrollIntoViewIfNeeded();
  const { title, value } = await product.evaluate(input => {
    const rect = input.getBoundingClientRect();
    const target = document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2);
    return { title: target?.closest("[title]")?.title, value: input.value };
  });
  assert.ok(value);
  assert.equal(title, value, "品名应在可编辑和只读状态下均可悬停查看全文");
}

// Page creation, isolated login and optional recording belong to the caller.
export async function verifyBrowser({ page, actors, openReviewer, checkpoint = async () => {} }) {
  const base = new URL(page.url());
  assert.ok(["localhost", "127.0.0.1"].includes(base.hostname));
  const root = base.origin + "/purchasing";
  const button = (p, name) => p.getByRole("button", { name, exact: true }).first();
  const field = (p, name) => p.locator(`[formcontrolname="${name}"]`);
  const visible = (p, name) => p.getByText(name, { exact: true }).first().waitFor({ state: "visible" });
  const wait = (p, operation) => p.waitForResponse(r =>
    new URL(r.url()).pathname === "/graphql/" + operation && r.request().method() === "POST");
  const run = async (p, action, name, status = 200) => {
    const operation = action + "PurchaseOrder";
    const [response] = await Promise.all([wait(p, operation), button(p, name).click()]);
    const result = await response.json();
    assert.equal(response.status(), status, result.errors?.[0]?.message ?? operation);
    if (status === 200) {
      assert.ok(!result.errors);
      assert.ok(result.data[operation].id);
      return result.data[operation].id;
    }
    return revisionConflictMessage(result);
  };

  const tag = actors.username + "-UI";
  if (base.pathname !== "/purchasing") await page.goto(root, { waitUntil: "domcontentloaded" });
  await visible(page, "采购订单");
  await button(page, "新建").waitFor();
  await checkpoint(page, "采购订单列表");
  const cell = (label, index) => page.getByLabel(label, { exact: true }).nth(index);
  const note = field(page, "note");
  const newOrder = async reference => {
    await button(page, "新建").click();
    await field(page, "reference").fill(reference);
    const supplier = field(page, "supplierId");
    await supplier.click();
    await supplier.locator("input").fill(actors.username);
    await page.getByText("供应商 " + actors.username, { exact: true }).first().click();
    await cell("品名", 0).fill("检测仪");
    await cell("单价", 0).fill("1.005");
  };
  const whileSaving = async (p, action, check, status = 200) => {
    const paused = Promise.withResolvers();
    const release = Promise.withResolvers();
    await p.route(url => url.pathname === "/graphql/" + action + "PurchaseOrder", async route => {
      paused.resolve(route.request());
      await release.promise;
      await route.continue();
    }, { times: 1 });
    const pending = run(p, action, "保存", status);
    try {
      const request = await Promise.race([paused.promise, pending.then(() => { throw new Error("The request was not held"); })]);
      await check(request);
    } finally {
      release.resolve();
    }
    return pending;
  };
  const saveAndReopen = async (action, reference, text) => {
    await note.fill(text);
    const id = await whileSaving(page, action, async () => {
      await page.locator("edit-page-layout [inert] [formcontrolname=note]").waitFor({ state: "attached" });
      assert.ok(await button(page, "保存").isDisabled());
      assert.ok(await button(page, "取消").isDisabled());
      assert.equal(await note.evaluate(el => { el.focus(); return el === document.activeElement; }), false);
      assert.equal(await note.inputValue(), text);
      await checkpoint(page, action === "create" ? "新建保存期间锁定输入" : "编辑保存期间锁定输入");
    });
    await page.waitForURL(u => u.pathname === "/purchasing");
    const row = page.locator("tr").filter({ hasText: reference }).first();
    await row.getByText("编辑", { exact: true }).click();
    await page.waitForURL(root + "/edit/" + id);
    await note.waitFor();
    assert.equal(await note.inputValue(), text);
    return id;
  };

  const retainedTag = actors.username + "-continued";
  await newOrder(retainedTag);
  const retainedId = await saveAndReopen("create", retainedTag, "第一次保存");
  const retainedPath = await page.locator("edit-page-layout geex-page-header").locator("nz-breadcrumb-item, .geex-page-title").allTextContents();
  assert.deepEqual(retainedPath.map(text => text.trim()), ["采购订单", "编辑采购订单", retainedTag]);
  assert.equal(await field(page, "reference").inputValue(), retainedTag);
  await note.fill("临时修改");
  await note.fill("第一次保存");
  await visible(page, "修改后请先保存.");
  assert.ok(await button(page, "提交审批").isDisabled());
  assert.equal(await saveAndReopen("edit", retainedTag, "连续保存"), retainedId);
  const extra = page.locator("edit-page-layout .geex-edit-extra");
  const dividerWidth = () => extra.evaluate(el => {
    const divider = getComputedStyle(el, "::after");
    return divider.content === "none" ? 0 : parseFloat(divider.borderInlineStartWidth);
  });
  assert.equal(await dividerWidth(), 1, "提交审批和保存之间应显示竖线");
  assert.equal(await run(page, "submit", "提交审批"), retainedId);
  await page.waitForURL(root + "/edit/" + retainedId);
  await visible(page, "待审批");
  assert.equal(await field(page, "reference").inputValue(), retainedTag);
  assert.equal(await note.inputValue(), "连续保存");
  assert.ok(await note.isDisabled());
  assert.equal(await dividerWidth(), 0, "没有确认操作组时应隐藏竖线");
  await checkpoint(page, "新建与编辑后回读并提交同一订单");

  await page.goto(root, { waitUntil: "domcontentloaded" });
  await newOrder(tag);
  await verifyEditSpacing(page);
  assert.equal(await extra.isVisible(), false, "只有保存和取消时应隐藏附加操作组");
  await button(page, "添加明细").click();
  await cell("品名", 1).fill("标定费");
  await cell("单价", 1).fill("1.005");
  await cell("数量", 1).fill("0");
  const invalidLines = page.getByText("请至少添加一条数量和单价均大于零的明细.", { exact: true });
  await invalidLines.waitFor();
  assert.equal(await button(page, "保存").isDisabled(), true);
  await checkpoint(page, "零数量禁止保存");
  await cell("数量", 1).fill("1");
  await invalidLines.waitFor({ state: "hidden" });
  const [chooser] = await Promise.all([
    page.waitForEvent("filechooser"),
    button(page, "上传附件").click(),
  ]);
  const [upload] = await Promise.all([
    wait(page, "createBlobObject"),
    chooser.setFiles({
      name: "quotation.txt", mimeType: "text/plain", buffer: Buffer.from("PO:" + tag),
    }),
  ]);
  assert.equal(upload.status(), 200);
  assert.ok((await upload.json()).data.createBlobObject.id);
  await button(page, "上传附件").waitFor();
  await visible(page, "quotation.txt");
  await checkpoint(page, "供应商/两行明细/附件");
  const id = await run(page, "create", "保存");
  const detail = root + "/edit/" + id;
  await page.waitForURL(u => u.pathname === "/purchasing");
  const row = page.locator("tr").filter({ hasText: tag }).first();
  assert.match(await row.innerText(), /\b2\.02\b/);
  await checkpoint(page, "逐行舍入后合计 2.02");
  await row.getByText("编辑", { exact: true }).click();
  await visible(page, "quotation.txt");
  const open = async (p, state) => {
    if (p === page && new URL(p.url()).pathname === "/purchasing") {
      await row.getByText("编辑", { exact: true }).click();
      await p.waitForURL(detail);
    } else {
      await p.goto(detail, { waitUntil: "domcontentloaded" });
    }
    await visible(p, state);
    await p.locator(".cs-loader").waitFor({ state: "hidden" });
    const summary = p.locator("geex-page-header").getByText(state, { exact: true }).first();
    const header = p.locator("geex-page-header");
    const path = await header.locator("nz-breadcrumb-item, .geex-page-title").allTextContents();
    const editable = state === "草稿" || state === "已驳回";
    assert.deepEqual(path.map(text => text.trim()), editable ? ["采购订单", "编辑采购订单", tag] : ["采购订单", tag]);
    assert.equal(await header.locator(".geex-page-title").innerText(), tag);
    assert.ok(await summary.evaluate(el => {
      const rect = el.getBoundingClientRect();
      return el.contains(document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2));
    }), "Order state is obscured");
    await visible(p, "quotation.txt");
    assert.equal(p.url(), detail);
    await verifyProductTitle(p);
  };
  const [stale] = await Promise.all([
    page.context().waitForEvent("page"),
    page.evaluate(() => { window.open(location.href, "_blank"); }),
  ]);
  try {
    await field(stale, "note").fill("另一份尚未提交的修改");
    await checkpoint(stale, "同一版本的第二份输入");
    await note.fill("已保存的备注");
    // Hold the real edit before the other tab can notify this draft of the new revision.
    const message = await whileSaving(stale, "edit", async request => {
      const draft = request.postDataJSON().variables.request;
      assert.equal(draft.id, id);
      assert.ok(draft.revision);
      const [accepted, savedId] = await Promise.all([wait(page, "editPurchaseOrder"), run(page, "edit", "保存")]);
      assert.equal(savedId, id);
      const saved = accepted.request().postDataJSON().variables.request;
      assert.equal(saved.id, id);
      assert.equal(saved.revision, draft.revision);
      await page.waitForURL(u => u.pathname === "/purchasing");
    }, 409);
    assert.equal(await field(stale, "note").inputValue(), "另一份尚未提交的修改");
    const notice = stale.locator(".ant-notification-notice").filter({ hasText: message }).first();
    await notice.click({ trial: true });
    await checkpoint(stale, "版本冲突后保留输入");
  } finally {
    await stale.close();
  }
  await open(page, "草稿");
  assert.equal(await note.inputValue(), "已保存的备注");
  const act = async (p, action, name, state) => {
    assert.equal(await run(p, action, name), id);
    await visible(p, state);
    assert.equal(p.url(), detail);
    await checkpoint(p, name + "后回读 " + state);
  };
  await act(page, "submit", "提交审批", "待审批");
  assert.equal(await field(page, "reference").isDisabled(), true);
  await act(page, "withdraw", "撤回", "草稿");
  assert.equal(await field(page, "reference").isDisabled(), false);
  await act(page, "submit", "提交审批", "待审批");
  const reviewer = await openReviewer(actors);
  assert.notEqual(reviewer.context(), page.context());
  await open(reviewer, "待审批");
  await checkpoint(reviewer, "另一账号打开待审批订单");
  await act(reviewer, "reject", "驳回", "已驳回");
  await open(page, "已驳回");
  await note.fill("修订后重新送审");
  await checkpoint(page, "驳回后修改备注");
  await run(page, "edit", "保存");
  await page.waitForURL(u => u.pathname === "/purchasing");
  await open(page, "已驳回");
  assert.equal(await note.inputValue(), "修订后重新送审");
  await act(page, "submit", "提交审批", "待审批");
  await open(reviewer, "待审批");
  assert.equal(await field(reviewer, "note").inputValue(), "修订后重新送审");
  await checkpoint(reviewer, "重新送审的备注");
  await act(reviewer, "approve", "通过", "已通过");
  await open(page, "已通过");
  assert.equal(await field(page, "reference").isDisabled(), true);
  assert.equal(await button(page, "保存").count(), 0);
  assert.equal(await button(page, "上传附件").count(), 0);
  assert.equal(await page.locator("geex-upload .ant-upload-list-item-actions button:enabled").count(), 0);
  await checkpoint(page, "通过后发起人只读");
  return { id, reference: tag, url: detail };
}
