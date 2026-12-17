import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import "@angular/compiler";
import { register } from "node:module";
import { of } from "rxjs";
import { buildSchema, validate } from "graphql";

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
    const payment = { id: "1", requestNo: "attempt", clientSn: "sn" };
    const refund = { id: "2", refundRequestNo: "refund", clientSn: "sn" };
    const { payments, calls } = setup({ createPayment: { payment }, createPaymentRefund: refund });
    const input = { requestNo: "attempt", amount: 10, subject: "Order", businessOrderId: "order" };
    const request = { refundRequestNo: "refund", clientSn: "sn", amount: 1 };
    for (let i = 0; i < 2; i++) {
      assert.deepEqual((await payments.createPayment(input)).payment, payment);
      assert.deepEqual(await payments.createPaymentRefund(request), refund);
    }
    assert.deepEqual(calls.map(c => c.variables.request), [input, request, input, request]);
    assert.equal(await payments.createPayment({ ...input, requestNo: "another" }), null);
    assert.equal(await payments.createPaymentRefund({ ...request, refundRequestNo: "another" }), null);
    assert.equal(await payments.createPaymentRefund({ ...request, clientSn: "other" }), null);
  });

  it("separates querying review cases from confirming a successful payment", async () => {
    const payment = { id: "1", clientSn: "sn", status: "ReviewRequired" };
    const { payments, calls } = setup({ confirmPaymentReview: payment });
    await payments.loadPayments({ reviewOnly: true });
    assert.deepEqual(calls[0].variables.filter, { status: { eq: "ReviewRequired" } });
    assert.equal(await payments.confirmPaymentReview("sn"), null);
    payment.status = "Succeeded";
    assert.equal(await payments.confirmPaymentReview("other"), null);
    assert.deepEqual(await payments.confirmPaymentReview("sn"), payment);
    assert.deepEqual(calls.at(-1).variables, { clientSn: "sn" });
  });

  it("validates the operations sent by the SDK", { skip: !process.env.GEEX_PAYMENTS_SCHEMA }, async () => {
    const schema = buildSchema(fs.readFileSync(process.env.GEEX_PAYMENTS_SCHEMA, "utf8"), { assumeValid: true });
    const { calls, payments } = setup({});
    await payments.loadPayments();
    await payments.loadPayment("sn");
    await payments.loadPaymentRefunds();
    await payments.createPayment({ requestNo: "attempt", subject: "Order", amount: 10 });
    await payments.createPaymentRefund({ refundRequestNo: "refund", clientSn: "sn", amount: 1 });
    await payments.syncPaymentRefund("refund");
    for (const action of ["syncPayment", "closePayment", "revokePayment", "confirmPaymentReview"])
      await payments[action]("sn");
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

  it("exposes createPayment on payments module API", () => {
    const types = fs.readFileSync(path.join(__dirname, "payments.types.ts"), "utf8");
    assert.match(types, /createPayment\(/);
    assert.match(types, /createPaymentRefund\(/);
    const moduleSource = fs.readFileSync(path.join(__dirname, "payments.module.ts"), "utf8");
    assert.match(moduleSource, /async createPayment/);
    assert.match(moduleSource, /GQL_CREATE_PAYMENT/);
  });
});
