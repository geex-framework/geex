import assert from "node:assert/strict";
import { revisionConflictMessage } from "./assertions.mjs";
import { createHash, randomBytes } from "node:crypto";

// The caller owns the isolated host and the authenticated administrator session.
export async function verify({ endpoint, authorization, loginReviewer, record, withReviewer }) {
  const base = new URL(endpoint);
  assert.ok(["localhost", "127.0.0.1"].includes(base.hostname) && base.pathname === "/graphql");
  assert.ok(authorization);
  assert.equal(typeof loginReviewer, "function", "Supply the isolated host's sign-in flow for the reviewer.");
  const tag = "po" + randomBytes(5).toString("hex");
  const password = randomBytes(12).toString("hex") + "Ab1!";
  const credential = createHash("md5").update(password).digest("hex");
  const selection = "id reference revision status supplierId lines { description quantity unitPrice amount } total note attachmentIds submittedById decidedById";
  const client = (header, actor) => async (operation, query, variables, expectedError) => {
    const response = await fetch(endpoint + "/" + operation, {
      method: "POST", headers: { "content-type": "application/json", ...(header ? { authorization: header } : {}) },
      body: JSON.stringify({ query, variables, operationName: operation }),
    });

    const { data, errors } = await response.json();
    const failure = errors?.map(x => x.message).join(" ");
    record({ operation, actor, status: response.status, expectedError: !!expectedError, error: failure,
      code: errors?.[0]?.extensions?.code, reason: errors?.[0]?.extensions?.reason,
      ...(operation.endsWith("PurchaseOrder") || operation === "purchaseOrderById" ? { result: data?.[operation] } : {}) });
    if (expectedError) {
      assert.equal(response.status, expectedError === "forbidden" ? 403 : expectedError === "conflict" ? 409 : 400, operation + ": " + failure);
      if (expectedError === "conflict") revisionConflictMessage({ errors, data });
      else assert.match(failure ?? "", expectedError === "forbidden" ? /权限|授权|authorized|policy|forbidden/i : expectedError, operation + ": " + failure);
      assert.equal(data?.[operation] ?? null, null);
      return;
    }
    assert.equal(response.status, 200, operation + ": " + failure);
    assert.ok(!failure, operation + ": " + failure);
    return data[operation];
  };
  const admin = client(authorization, "admin");
  const mutate = (call, op, request, fields = "id", error) => {
    const type = op[0].toUpperCase() + op.slice(1) + "Request";
    return call(op, `mutation ${op}($request: ${type}!) { ${op}(request: $request) ${fields ? "{ " + fields + " }" : ""} }`, { request }, error);
  };
  const reviewer = await mutate(admin, "createUser", { username: tag, nickname: "采购复核员", password: credential }, "id username");
  const permissions = ["purchasing_query_purchaseOrder", "suppliers_query_supplier",
    ...["create", "edit", "submit", "approve", "reject", "withdraw"].map(action => "purchasing_mutation_" + action + "PurchaseOrder")];
  const authenticate = async () => {
    const header = await loginReviewer({ username: tag, password });
    assert.ok(header);
    const signedIn = client(header, "reviewer");
    const user = await signedIn("currentUser", "query currentUser { currentUser { id } }", {});
    assert.equal(user?.id, reviewer.id);
    return signedIn;
  };
  const supplier = await mutate(admin, "createSupplier", { name: "供应商 " + tag });
  const line = { description: "样品", quantity: 1, unitPrice: 1.005 };
  const request = { supplierId: supplier.id, lines: [line, line], reference: tag, note: "原备注" };
  const unauthorized = await authenticate();
  await mutate(unauthorized, "createPurchaseOrder", request, "id", "forbidden");
  const { permissionRevision } = await admin("userPermissionDetails",
    "query userPermissionDetails($userId: String!) { userPermissionDetails(userId: $userId) { permissionRevision } }",
    { userId: reviewer.id });
  assert.equal(await mutate(admin, "authorize", {
    authorizeTargetType: "User", target: reviewer.id, permissionRevision, allowedPermissions: permissions,
  }, ""), true);
  const other = await authenticate();
  const invalid = [
    [{ supplierId: "" }, /SupplierId/],
    [{ supplierId: randomBytes(12).toString("hex") }, /供应商/],
    [{ lines: [] }, /明细/],
    [{ lines: [{ ...line, quantity: 0 }] }, /明细/],
    [{ lines: [{ ...line, unitPrice: -1 }] }, /明细/],
    [{ attachmentIds: [randomBytes(12).toString("hex")] }, /附件/],
  ];
  for (const [patch, error] of invalid) await mutate(admin, "createPurchaseOrder", { ...request, ...patch }, "id", error);
  const list = () => admin("purchaseOrder", "query purchaseOrder($request: QueryPurchaseOrderRequest!) { purchaseOrder(request: $request, skip: 0, take: 10) { totalCount items { id reference } } }", { request: { reference: tag } });
  assert.equal((await list()).totalCount, 0);
  const { id } = await mutate(admin, "createPurchaseOrder", request);
  assert.deepEqual((await list()).items, [{ id, reference: tag }]);
  const read = () => admin("purchaseOrderById", `query purchaseOrderById($id: String!) { purchaseOrderById(id: $id) { ${selection} } }`, { id });
  let item = await read();
  assert.ok(item.revision);
  assert.equal(item.status, "Draft");
  assert.deepEqual(item.lines.map(x => x.amount), [1.01, 1.01]);
  assert.equal(item.total, 2.02);
  assert.deepEqual(item.attachmentIds, []);
  const change = async (actor, action, expected, patch = {}, error) => {
    const before = item;
    const result = await mutate(actor, action + "PurchaseOrder", { id, revision: before.revision, ...patch }, "id status", error);
    item = await read();
    if (error) return assert.deepEqual(item, before, "rejected changes cannot alter the order");
    assert.equal(result.id, id);
    assert.equal(result.status, expected);
    assert.equal(item.status, expected);
    assert.notEqual(item.revision, before.revision);
  };
  const stale = item.revision;
  await change(admin, "edit", "Draft", { reference: tag + "-edited" });
  assert.equal(item.note, request.note);
  await change(admin, "edit", "Draft", { note: "stale", revision: stale }, "conflict");
  await change(admin, "edit", "Draft", { lines: [] }, /明细/);
  await change(admin, "edit", "Draft", { note: null });
  assert.equal(item.note, null);
  const race = async note => {
    const response = await fetch(endpoint + "/editPurchaseOrder", {
      method: "POST", headers: { "content-type": "application/json", authorization },
      body: JSON.stringify({ operationName: "editPurchaseOrder",
        query: "mutation editPurchaseOrder($request: EditPurchaseOrderRequest!) { editPurchaseOrder(request: $request) { id } }",
        variables: { request: { id, revision: item.revision, note } } }),
    });
    const payload = await response.json();
    const code = payload.errors?.[0]?.extensions?.code;
    record({ operation: "concurrentEdit", actor: "admin", note, status: response.status, code });
    if (response.status === 409) assert.equal(code, "Conflict");
    else assert.equal(payload.data?.editPurchaseOrder.id, id);
    return { note, status: response.status };
  };
  const concurrent = await Promise.all([race("first"), race("second")]);
  assert.deepEqual(concurrent.map(r => r.status).sort(), [200, 409]);
  item = await read();
  assert.equal(item.note, concurrent.find(r => r.status === 200).note);
  await change(admin, "submit", "Submitted");
  await change(admin, "approve", "Submitted", {}, /其他审批人/);
  await change(other, "withdraw", "Submitted", {}, /发起人/);
  await change(admin, "edit", "Submitted", { note: "illegal" }, /不允许编辑/);
  await change(admin, "withdraw", "Draft");
  await change(admin, "submit", "Submitted");
  await change(other, "reject", "Rejected");
  assert.equal(item.decidedById, reviewer.id);
  await change(admin, "edit", "Rejected", { lines: [{ ...line, quantity: 2 }] });
  assert.equal(item.total, 2.01);
  await change(admin, "submit", "Submitted");
  assert.equal(item.decidedById, null);
  await change(other, "approve", "Approved");
  assert.equal(item.decidedById, reviewer.id);
  await change(admin, "edit", "Approved", { note: "illegal" }, /不允许编辑/);
  await change(admin, "withdraw", "Approved", {}, /发起人/);
  if (withReviewer) await withReviewer({ username: tag, password, supplier, id });
  return { id, tag, reviewerId: reviewer.id };
}
