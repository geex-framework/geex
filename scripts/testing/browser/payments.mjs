import assert from "node:assert/strict";
import { button, loseReceipt, row } from "./harness.mjs";

export async function recoverRefund(t, { page, graphql }) {
  const { payments } = await graphql("query { payments(take: 10) { items { clientSn subject } } }");
  const { clientSn } = payments.items.find(item => item.subject === "周转箱押金");
  await row(page, clientSn).waitFor();
  assert.equal(await button(page, "创建支付").count(), 0);
  await button(page, "创建退款").click();
  const dialog = page.getByRole("dialog");
  const number = dialog.locator("code");
  const requestNo = await number.innerText();
  const original = dialog.locator('input[formControlName="clientSn"]');
  const amount = dialog.locator('input[formControlName="amount"]');
  await original.fill(clientSn);
  await button(dialog, "核对可退余额").click();
  await dialog.getByText("可退款 100", { exact: true }).waitFor();
  await amount.fill("30");

  const path = "/graphql/createPaymentRefund";
  const { createPaymentRefund: first } = await loseReceipt(page, path, button(dialog, "创建退款"));
  assert.ok(first.id);
  assert.equal(first.refundRequestNo, requestNo);
  assert.equal(first.status, "Succeeded");
  await dialog.getByText("上次申请尚未核实").waitFor();
  await page.reload();
  await row(page, clientSn).waitFor();
  await button(page, "创建退款").click();
  await dialog.getByText("上次申请尚未核实").waitFor();
  assert.equal(await number.innerText(), requestNo);
  assert.equal(await original.inputValue(), clientSn);
  assert.equal(await amount.inputValue(), "30");
  const [receipt] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === path),
    button(dialog, "按原号核实并继续").click(),
  ]);
  const { data, errors } = await receipt.json();
  assert.equal(errors, undefined);
  assert.equal(data.createPaymentRefund.id, first.id);
  await dialog.waitFor({ state: "hidden" });
  await row(page, requestNo).waitFor();
  await page.reload();
  await row(page, requestNo).getByText(clientSn, { exact: true }).waitFor();
  const { payment, paymentRefunds } = await graphql(`query($sn: String!) {
    payment(clientSn: $sn) { amount refundedAmount reservedRefundAmount remainingRefundableAmount }
    paymentRefunds(take: 10) { items { id refundRequestNo clientSn amount status } }
  }`, { sn: clientSn });
  assert.deepEqual(paymentRefunds.items.filter(item => item.clientSn === clientSn), [
    { id: first.id, refundRequestNo: requestNo, clientSn, amount: 30, status: "Succeeded" },
  ]);
  assert.deepEqual(payment, { amount: 100, refundedAmount: 30, reservedRefundAmount: 0, remainingRefundableAmount: 70 });
  t.diagnostic(JSON.stringify({ requestNo, firstId: first.id, recoveredId: data.createPaymentRefund.id, payment }));
}
