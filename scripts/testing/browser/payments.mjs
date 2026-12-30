import assert from "node:assert/strict";
import { button, loseReceipt, reload, row } from "./harness.mjs";

const refundPath = "/graphql/createPaymentRefund";

async function paymentNumber({ graphql, page }, subject) {
  const { payments } = await graphql("query { payments(take: 10) { items { clientSn subject } } }");
  const matches = payments.items.filter(item => item.subject === subject);
  assert.equal(matches.length, 1);
  const { clientSn } = matches[0];
  await row(page, clientSn).getByText(subject, { exact: true }).waitFor();
  return clientSn;
}

async function prepareRefund(page, clientSn, value) {
  await button(page, "创建退款").click();
  const dialog = page.getByRole("dialog").filter({ has: page.locator('input[formControlName="clientSn"]') });
  const number = dialog.locator("code").filter({ hasText: /\S/ });
  const original = dialog.locator('input[formControlName="clientSn"]');
  const amount = dialog.locator('input[formControlName="amount"]');
  await original.fill(clientSn);
  await button(dialog, "核对可退余额").click();
  await dialog.getByText("可退款 100", { exact: true }).waitFor();
  await amount.fill(String(value));
  await number.waitFor();
  const requestNo = await number.innerText();
  return { dialog, number, requestNo, original, amount };
}

async function refundLedger({ graphql }, sn) {
  return graphql(`query($sn: String!) {
    payment(clientSn: $sn) { amount refundedAmount reservedRefundAmount remainingRefundableAmount }
    paymentRefunds(filter: { clientSn: { eq: $sn } }, take: 10) {
      totalCount items { id refundRequestNo clientSn amount status }
    }
  }`, { sn });
}

async function issueRefund(page, form, expectedStatus = 200) {
  const [response] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === refundPath),
    button(form.dialog, "创建退款").click(),
  ]);
  assert.equal(response.status(), expectedStatus);
  const { data, errors } = await response.json();
  if (expectedStatus === 409) {
    assert.ok(errors?.length);
    assert.ok(!data?.createPaymentRefund);
    return;
  }
  assert.equal(errors, undefined);
  const refund = data.createPaymentRefund;
  assert.ok(refund.id);
  assert.equal(refund.status, "Succeeded");
  await form.dialog.waitFor({ state: "hidden" });
  await row(page, refund.refundRequestNo).waitFor();
  return refund;
}

export async function concurrentRefund(t, first, second, delivery) {
  const { page } = second;
  const missed = delivery === "missed";
  const sn = await paymentNumber(first, missed ? "托盘押金" : "冷链箱押金");
  let dropped = 0;
  if (missed) {
    // Only this desk misses the update. The original mutation still reaches the server.
    await page.routeWebSocket(url => url.pathname === "/graphql", socket => {
      socket.connectToServer().onMessage(message => {
        const change = JSON.parse(String(message)).payload?.data?.onDataChange;
        if (change?.dataChangeType === "Payment") dropped++;
        else socket.send(message);
      });
    });
    await reload(page);
  }
  await row(page, sn).waitFor();
  const a = await prepareRefund(first.page, sn, 30);
  const b = await prepareRefund(page, sn, 20);
  assert.notEqual(a.requestNo, b.requestNo);
  let submissions = 0;
  page.on("request", request => {
    if (new URL(request.url()).pathname === refundPath) submissions++;
  });

  const paid = await issueRefund(first.page, a);
  assert.equal(paid.refundRequestNo, a.requestNo);
  if (missed) await issueRefund(page, b, 409);

  const review = page.getByRole("dialog").filter({ hasText: "数据已发生变化" });
  await button(review, "暂不刷新").click();
  await review.waitFor({ state: "hidden" });
  assert.equal(await b.amount.inputValue(), "20");
  await button(b.dialog, "核对可退余额").click();
  await button(review, "刷新数据").click();
  await b.dialog.getByText("可退款 70", { exact: true }).waitFor();
  assert.equal(Number(await b.amount.inputValue()), 0);
  assert.equal(submissions, missed ? 1 : 0);
  if (missed) assert.ok(dropped > 0);
  const before = await refundLedger(second, sn);
  assert.equal(before.paymentRefunds.totalCount, 1);
  assert.equal(before.paymentRefunds.items[0].id, paid.id);
  assert.deepEqual(before.payment, { amount: 100, refundedAmount: 30, reservedRefundAmount: 0, remainingRefundableAmount: 70 });

  const verifiedNo = await b.number.innerText();
  await b.amount.fill("20");
  const approved = await issueRefund(page, b);
  assert.equal(approved.refundRequestNo, verifiedNo);
  assert.equal(submissions, missed ? 2 : 1);
  assert.notEqual(paid.id, approved.id);
  await reload(page);
  for (const refund of [paid, approved])
    await row(page, refund.refundRequestNo).getByText(sn, { exact: true }).waitFor();

  const { payment, paymentRefunds } = await refundLedger(first, sn);
  assert.equal(paymentRefunds.totalCount, 2);
  for (const [refund, amount] of [[paid, 30], [approved, 20]]) {
    assert.deepEqual(paymentRefunds.items.find(item => item.id === refund.id), {
      id: refund.id, refundRequestNo: refund.refundRequestNo, clientSn: sn, amount, status: "Succeeded",
    });
  }
  assert.deepEqual(payment, { amount: 100, refundedAmount: 50, reservedRefundAmount: 0, remainingRefundableAmount: 50 });
  t.diagnostic(JSON.stringify({ delivery, dropped, before: before.payment, payment, refunds: paymentRefunds.items }));
}

export async function reviewLatePayment(t, desk, reviewer) {
  const clientSn = await paymentNumber(desk, "加急配送费");
  const transactionId = "late-" + clientSn;
  async function reportCharge() {
    const receipt = await desk.page.request.post("/payments/notify/shouqianba", { data: { clientSn, transactionId } });
    assert.equal(receipt.status(), 200);
  }
  async function readPayment() {
    const { payment } = await reviewer.graphql(`query($clientSn: String!) {
      payment(clientSn: $clientSn) {
        clientSn revision status transactionId reviewReason reviewConfirmedAt paidAt remainingRefundableAmount
      }
    }`, { clientSn });
    assert.equal(payment.clientSn, clientSn);
    return payment;
  }

  const original = row(desk.page, clientSn);
  await original.getByText("关闭", { exact: true }).click();
  const close = desk.page.getByRole("dialog").filter({ hasText: "确认关闭该支付单?" });
  await button(close, /确\s*定/).click();
  await original.getByText("Closed", { exact: true }).waitFor();
  assert.equal((await readPayment()).status, "Closed");

  await desk.page.bringToFront();
  const onHold = original.getByText("待核实", { exact: true });
  await reportCharge();
  await onHold.waitFor();
  await reload(desk.page);
  await onHold.waitFor();
  assert.equal(await original.getByText("核实收款", { exact: true }).count(), 0);
  const pending = await readPayment();
  assert.equal(pending.status, "ReviewRequired");
  assert.equal(pending.reviewReason, "Closed");
  assert.equal(pending.transactionId, transactionId);
  assert.equal(pending.paidAt, null);
  assert.equal(pending.reviewConfirmedAt, null);
  assert.equal(pending.remainingRefundableAmount, 0);
  const denied = await desk.execute(`mutation($request: ConfirmPaymentReviewRequest!) {
    confirmPaymentReview(request: $request) { status }
  }`, { request: { clientSn, revision: pending.revision } }, 403);
  assert.ok(denied.errors?.length);
  assert.deepEqual(await readPayment(), pending);

  const { page } = reviewer;
  await reload(page);
  const item = row(page, clientSn);
  const verify = item.getByText("核实收款", { exact: true });
  const decision = page.getByRole("dialog").filter({ hasText: "确认订单仍可履约?" });
  await verify.click();
  await button(decision, /取\s*消/).click();
  await decision.waitFor({ state: "hidden" });
  await reportCharge();
  assert.deepEqual(await readPayment(), pending);

  await verify.click();
  await button(decision, /确\s*定/).click();
  await item.getByText("Succeeded", { exact: true }).waitFor();
  const confirmed = await readPayment();
  assert.equal(confirmed.status, "Succeeded");
  assert.equal(confirmed.transactionId, transactionId);
  assert.ok(confirmed.reviewConfirmedAt && confirmed.paidAt);
  assert.equal(confirmed.remainingRefundableAmount, 65);
  await reportCharge();
  await reload(page);
  await item.getByText("Succeeded", { exact: true }).waitFor();
  assert.equal(await verify.count(), 0);
  assert.deepEqual(await readPayment(), confirmed);
  t.diagnostic(JSON.stringify({ pending, confirmed }));
}

export async function recoverRefund(t, actor) {
  const { page } = actor;
  const clientSn = await paymentNumber(actor, "周转箱押金");
  const { dialog, number, requestNo, original, amount } = await prepareRefund(page, clientSn, 30);
  const { createPaymentRefund: first } = await loseReceipt(page, refundPath, button(dialog, "创建退款"));
  assert.ok(first.id);
  assert.equal(first.refundRequestNo, requestNo);
  assert.equal(first.status, "Succeeded");
  await dialog.getByText("上次申请尚未核实").waitFor();
  await reload(page);
  await row(page, clientSn).waitFor();
  await button(page, "创建退款").click();
  await dialog.getByText("上次申请尚未核实").waitFor();
  assert.equal(await number.innerText(), requestNo);
  assert.equal(await original.inputValue(), clientSn);
  assert.equal(await amount.inputValue(), "30");
  const [receipt] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === refundPath),
    button(dialog, "按原号核实并继续").click(),
  ]);
  const { data, errors } = await receipt.json();
  assert.equal(errors, undefined);
  assert.equal(data.createPaymentRefund.id, first.id);
  await dialog.waitFor({ state: "hidden" });
  await row(page, requestNo).waitFor();
  await reload(page);
  await row(page, requestNo).getByText(clientSn, { exact: true }).waitFor();
  const { payment, paymentRefunds } = await refundLedger(actor, clientSn);
  assert.equal(paymentRefunds.totalCount, 1);
  assert.deepEqual(paymentRefunds.items, [
    { id: first.id, refundRequestNo: requestNo, clientSn, amount: 30, status: "Succeeded" },
  ]);
  assert.deepEqual(payment, { amount: 100, refundedAmount: 30, reservedRefundAmount: 0, remainingRefundableAmount: 70 });
  t.diagnostic(JSON.stringify({ requestNo, firstId: first.id, recoveredId: data.createPaymentRefund.id, payment }));
}
