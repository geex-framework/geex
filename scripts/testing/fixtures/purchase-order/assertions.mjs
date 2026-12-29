import assert from "node:assert/strict";

export function revisionConflictMessage({ errors, data }) {
  assert.equal(errors?.length, 1);
  const [error] = errors;
  assert.equal(error.extensions?.code, "Conflict");
  assert.equal(error.extensions.reason, "RevisionChanged");
  assert.equal(data?.editPurchaseOrder ?? null, null);
  assert.equal(typeof error.message, "string");
  assert.ok(error.message.trim());
  return error.message;
}
