import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import "@angular/compiler";
import { register } from "node:module";
import { of } from "rxjs";
import { buildSchema, validate, visit } from "graphql";

register("./test-loader.mjs", import.meta.url);
const { createPaymentsModule } = await import("../dist/fesm2022/geexcode-geex-extensions-payments.mjs");

const __dirname = path.dirname(fileURLToPath(import.meta.url));

describe("provideGeexPayments", () => {
  function setup(data) {
    const calls = [];
    const send = options => {
      calls.push(options);
      return of({ data });
    };
    const payments = createPaymentsModule({ get: () => ({ query: send, mutate: send }) });
    return { calls, payments };
  }

  it("keeps the attempt number on retries and rejects unrelated responses", async () => {
    const payment = { id: "1", requestNo: "attempt", clientSn: "sn", status: "Paying" };
    const refund = { id: "2", refundRequestNo: "refund", clientSn: "sn", status: "Processing" };
    const { payments, calls } = setup({ createPayment: { payment }, createPaymentRefund: refund });
    const input = { requestNo: "attempt", amount: 10, subject: "Order", businessOrderId: "order" };
    const request = { refundRequestNo: "refund", clientSn: "sn", amount: 1, revision: "reviewed" };
    for (let i = 0; i < 2; i++) {
      assert.deepEqual((await payments.createPayment(input)).payment, payment);
      assert.deepEqual(await payments.createPaymentRefund(request), refund);
    }
    assert.deepEqual(calls.map(c => c.variables.request), [input, request, input, request]);
    for (const call of calls) assert.equal(call.context.geexReconciledCreate, true);
    assert.equal(await payments.createPayment({ ...input, requestNo: "another" }), null);
    assert.equal(await payments.createPaymentRefund({ ...request, refundRequestNo: "another" }), null);
    assert.equal(await payments.createPaymentRefund({ ...request, clientSn: "other" }), null);
  });

  it("binds a refund sync to the selected row as well as the tenant-local number", async () => {
    const refund = { id: "row", refundRequestNo: "no", clientSn: "sn", status: "Processing" };
    const { payments, calls } = setup({ syncPaymentRefund: refund });
    assert.equal(await payments.syncPaymentRefund("no", ""), null);
    assert.equal(calls.length, 0);
    assert.equal(await payments.syncPaymentRefund("no", "other"), null);
    assert.equal(await payments.syncPaymentRefund("different", "row"), null);
    assert.equal(await payments.syncPaymentRefund("no", "row"), refund);
    assert.deepEqual(calls.at(-1).variables.request, { refundRequestNo: "no", expectedId: "row" });
  });

  for (const [action, status] of [["closePayment", "Closed"], ["revokePayment", "Revoked"], ["confirmPaymentReview", "Succeeded"]]) {
    it(action + " submits the exact reviewed revision and checks the receipt", async () => {
      const row = { id: "p", clientSn: "pay", status };
      const { calls, payments } = setup({ [action]: row });
      assert.equal(await payments[action]("pay"), null);
      assert.equal(await payments[action]("pay", null), null);
      assert.equal(calls.length, 0);
      for (const revision of ["", "seen"]) {
        assert.equal(await payments[action]("pay", revision), row);
        assert.deepEqual(calls.at(-1).variables.request, { clientSn: "pay", revision });
      }
      assert.equal(await payments[action]("other", "seen"), null);
      row.status = "Paying";
      assert.equal(await payments[action]("pay", "seen"), null);
    });
  }

  it("separates querying review cases from confirming a successful payment", async () => {
    const payment = { id: "1", clientSn: "sn", status: "ReviewRequired" };
    const { payments, calls } = setup({ payments: { items: [], totalCount: 0 }, confirmPaymentReview: payment });
    await payments.loadPayments({ reviewOnly: true });
    assert.deepEqual(calls[0].variables.filter, { status: { eq: "ReviewRequired" } });
    assert.equal(await payments.confirmPaymentReview("sn", "seen"), null);
    payment.status = "Succeeded";
    assert.equal(await payments.confirmPaymentReview("other", "seen"), null);
    assert.deepEqual(await payments.confirmPaymentReview("sn", "seen"), payment);
    assert.deepEqual(calls.at(-1).variables, { request: { clientSn: "sn", revision: "seen" } });
  });

  it("requires complete pages and never converts a missing page to zero results", async () => {
    const { payments, calls } = setup({ payments: null, paymentRefunds: { totalCount: 0 } });
    await assert.rejects(payments.loadPayments());
    await assert.rejects(payments.loadPaymentRefunds());
    assert.ok(calls.every(call => call.errorPolicy === "none"));
  });

  it("rejects sync receipts without a transaction status", async () => {
    const row = { id: "1", clientSn: "sn", refundRequestNo: "r" };
    const { payments } = setup({ syncPayment: row, syncPaymentRefund: row });
    assert.equal(await payments.syncPayment("sn"), null);
    assert.equal(await payments.syncPaymentRefund("r", "1"), null);
  });

  it("validates the operations sent by the SDK", { skip: !process.env.GEEX_PAYMENTS_SCHEMA }, async () => {
    const schema = buildSchema(fs.readFileSync(process.env.GEEX_PAYMENTS_SCHEMA, "utf8"), { assumeValid: true });
    const empty = { items: [], totalCount: 0 };
    const { calls, payments } = setup({ payments: empty, paymentRefunds: empty });
    await payments.loadPayments();
    await payments.loadPayment("sn");
    await payments.loadPaymentRefunds();
    await payments.createPayment({ requestNo: "attempt", subject: "Order", amount: 10 });
    await payments.createPaymentRefund({ refundRequestNo: "refund", clientSn: "sn", amount: 1, revision: "reviewed" });
    await payments.syncPaymentRefund("refund", "row");
    await payments.syncPayment("sn");
    await payments.closePayment("sn", "seen");
    await payments.revokePayment("sn", "seen");
    await payments.confirmPaymentReview("sn", "seen");
    for (const [input, field] of [["ClosePaymentRequest", "revision"], ["RevokePaymentRequest", "revision"],
      ["ConfirmPaymentReviewRequest", "revision"], ["SyncPaymentRefundRequest", "expectedId"]]) {
      assert.equal(String(schema.getType(input).getFields()[field].type), "String!", input + "." + field);
    }
    assert.equal(calls.length, 10);
    for (const call of calls)
      assert.deepEqual(validate(schema, call.query ?? call.mutation).map(e => e.message), []);
  });

  it("registers payments through core module contributions", () => {
    const source = fs.readFileSync(path.join(__dirname, "provide-geex-payments.ts"), "utf8");
    assert.match(source, /payments:/);
    assert.match(source, /provideGeexModuleContribution/);
  });

  it("covers payment and refund gql operations", () => {
    const gql = fs.readFileSync(path.join(__dirname, "graphql.ts"), "utf8");
    assert.match(gql, /payments\(/);
    assert.match(gql, /paymentRefunds\(/);
    assert.match(gql, /closePayment/);
    assert.match(gql, /revokePayment/);
    assert.match(gql, /createPayment\(/);
    assert.match(gql, /createPaymentRefund/);
    assert.match(gql, /syncPaymentRefund/);
  });

  it("reads a fresh prepay code only for one matching row and its synchronization", async () => {
    const row = { id: "p", requestNo: "n", status: "Paying", clientSn: "sn", channel: "Precreate",
      expireAt: "2030-01-01T10:00:00.000Z", codeUrl: "local:qr" };
    const { calls, payments } = setup({ payment: row, syncPayment: row, payments: { items: [], totalCount: 0 } });
    await payments.loadPayments();
    assert.equal(await payments.loadPayment("different"), null);
    assert.equal(await payments.loadPayment("sn"), row);
    assert.equal(await payments.syncPayment("sn"), row);
    const fields = options => {
      const names = [];
      visit(options.query ?? options.mutation, { Field: node => { names.push(node.name.value); } });
      return names;
    };
    assert.equal(fields(calls[0]).includes("codeUrl"), false);
    for (const call of calls) {
      if (call.query) assert.equal(call.fetchPolicy, "no-cache");
      const names = fields(call);
      for (const key of ["requestNo", "clientSn", "revision", "managedByOrder", "channel", "expireAt"]) assert.ok(names.includes(key), key);
      if (call !== calls[0]) assert.ok(names.includes("codeUrl"));
    }
  });

  it("exposes createPayment on payments module API", () => {
    const types = fs.readFileSync(path.join(__dirname, "payments.types.ts"), "utf8");
    assert.match(types, /createPayment\(/);
    assert.match(types, /createPaymentRefund\(/);
    const moduleSource = fs.readFileSync(path.join(__dirname, "payments.module.ts"), "utf8");
    assert.match(moduleSource, /async createPayment/);
    assert.match(moduleSource, /GQL_CREATE_PAYMENT/);
  });
});
