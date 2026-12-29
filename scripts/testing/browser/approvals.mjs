import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { button, reload, revisit } from "./harness.mjs";

export async function startApproval(applicant, name, nodes) {
  const { createApprovalFlow } = await applicant.graphql(`mutation($request: CreateApprovalFlowRequest!) {
    createApprovalFlow(request: $request) { id status }
  }`, { request: { name, requestNo: randomUUID(), nodes } });
  assert.equal(createApprovalFlow.status, "Processing");
  const { id } = createApprovalFlow;
  return { id, detail: "/approval-flows/inbox/" + id };
}

export function approvalTask(page, name) {
  return page.getByRole("row").filter({ hasText: name }).getByText("去处理", { exact: true });
}

async function confirmAction(page, dialog) {
  const success = page.getByText("操作成功", { exact: true });
  await success.waitFor({ state: "hidden" });
  await Promise.all([
    success.waitFor(),
    dialog.waitFor({ state: "hidden" }),
    button(dialog, /确\s*定/).click(),
  ]);
}

export async function confirmOpinion(page, opinion) {
  const dialog = page.getByRole("dialog");
  await dialog.locator("textarea").fill(opinion);
  await confirmAction(page, dialog);
}

export async function prepareInspection(applicant, reviewer, template, name, file) {
  await reviewer.graphql(`mutation($request: CreateApprovalFlowTemplateRequest!) {
    createApprovalFlowTemplate(request: $request) { id }
  }`, {
    request: {
      name: template, description: "核对到货时的温度记录",
      formFields: [{ key: "record", name: "随货记录", type: "File", required: true }],
      approvalFlowNodeTemplates: [{ id: "inspect", name: "质检复核", auditRole: "质检员", auditUserId: reviewer.id }],
    },
  });

  const page = applicant.page;
  await page.getByRole("link", { name: "审批事项" }).click();
  await button(page, "发起审批").click();
  const wizard = page.getByRole("dialog");
  await wizard.getByText(template, { exact: true }).click();
  await button(wizard, "下一步, 填写表单").click();
  const title = wizard.locator("input[formControlName=name]");
  await title.fill(name);
  const [chooser] = await Promise.all([
    page.waitForEvent("filechooser"), wizard.getByText("选择文件", { exact: true }).click(),
  ]);
  await chooser.setFiles(file);
  const attachment = wizard.getByRole("link", { name: file.name });
  await attachment.waitFor();
  return { page, wizard, title, attachment, submit: button(wizard, "提交并创建流程") };
}

export async function repeatReview(t, applicant, original, replacement, last, inbox) {
  const name = "夜班冷柜到货结算";
  const { id, detail } = await startApproval(applicant, name, [
    { name: "现场验收", auditUserId: original.id }, { name: "费用复核", auditUserId: last.id },
  ]);
  async function readFlow() {
    const { approvalFlowById } = await applicant.graphql(`query($id: String!) {
      approvalFlowById(id: $id) {
        status activeNode { auditUserId }
        nodes { index name auditUserId approvalComment isEffective }
      }
    }`, { id });
    return approvalFlowById;
  }
  async function openTask({ page }, step) {
    await approvalTask(page, name + " 需要您进行审批").click();
    await page.waitForURL(url => url.pathname === detail);
    await page.getByText("当前节点 " + step, { exact: true }).waitFor();
    await button(page, "通过").waitFor();
  }
  async function approve(actor, step, opinion) {
    await openTask(actor, step);
    await button(actor.page, "通过").click();
    await confirmOpinion(actor.page, opinion);
  }

  await openTask(original, "现场验收");
  await button(original.page, "转交").click();
  const transfer = original.page.getByRole("dialog");
  await transfer.locator("input").click();
  await transfer.locator("input").fill("reliefchecker");
  await original.page.getByTitle("reliefchecker", { exact: true }).click();
  await confirmAction(original.page, transfer);
  assert.equal((await readFlow()).activeNode.auditUserId, replacement.id);

  await approve(replacement, "现场验收", "到货无破损");
  await revisit(replacement.page, inbox);
  await openTask(last, "费用复核");
  await button(last.page, "驳回").click();
  const reject = last.page.getByRole("dialog");
  await reject.locator("nz-select").click();
  // Both inspectors have a step with the same name. Only the active inspector can receive a return.
  await last.page.getByTitle(/^\d+\. 现场验收$/).click();
  await confirmOpinion(last.page, "请复核随货发票");
  await revisit(last.page, inbox);
  const returned = await readFlow();
  assert.equal(returned.status, "Processing");
  assert.equal(returned.activeNode.auditUserId, replacement.id);
  await reload(original.page);
  await original.page.getByText("已转交", { exact: true }).first().waitFor();
  assert.equal(await button(original.page, "通过").count(), 0);

  await approve(replacement, "现场验收", "随货发票已复核");
  await approve(last, "费用复核", "同意结算");
  await applicant.page.getByRole("row").filter({ hasText: name + " 审批完成" }).waitFor();
  await reload(applicant.page);
  const saved = await readFlow();
  assert.equal(saved.status, "Finished");
  const path = saved.nodes.sort((a, b) => a.index - b.index);
  assert.deepEqual(path.filter(n => n.isEffective).map(n => [n.name, n.auditUserId, n.approvalComment]), [
    ["现场验收", replacement.id, "随货发票已复核"], ["费用复核", last.id, "同意结算"],
  ]);
  assert.deepEqual(path.filter(n => !n.isEffective).map(n => [n.auditUserId, n.approvalComment]), [
    [original.id, null], [replacement.id, "到货无破损"], [last.id, "请复核随货发票"],
  ]);
  t.diagnostic(JSON.stringify({ id, status: saved.status, decisions: path.map(n => n.approvalComment) }));
}
