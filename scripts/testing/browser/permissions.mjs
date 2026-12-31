import assert from "node:assert/strict";

const transfer = "identity_mutation_assignOrgs";

async function setTransferLimit(host, allow) {
  const code = "dispatch";
  const { tenantPermissionOptions: current } = await host.graphql(`query($code: String) {
    tenantPermissionOptions(code: $code) { version tenantRevision tenantName allowedPermissions }
  }`, { code });
  const allowedPermissions = current.allowedPermissions;
  assert.equal(allowedPermissions.includes(transfer), !allow);
  const { editTenant } = await host.graphql(`mutation($request: EditTenantRequest!) {
    editTenant(request: $request) { code }
  }`, { request: {
    code, name: current.tenantName, revision: current.tenantRevision,
    permissionLimit: { version: current.version, allowedPermissions: allow
      ? [...allowedPermissions, transfer] : allowedPermissions.filter(p => p !== transfer) },
  } });
  assert.equal(editTenant.code, code);
}

async function rosters(reader) {
  const { source, target } = await reader.graphql(`query {
    source: users(filter: {orgCodes: {some: {in: ["packing"]}}}) { items { id username } }
    target: users(filter: {orgCodes: {some: {in: ["inspection"]}}}) { items { id username } }
  }`);
  return {
    packing: source.items.map(u => u.username).sort(),
    inspection: target.items.map(u => u.username).sort(),
  };
}

export async function transferAfterRevocation(t, host, admin, supervisor) {
  const { orgs, users } = await supervisor.graphql(`query {
    orgs { items { id code } }
    users(filter: {username: {eq: "forklift"}}) { items { id } }
  }`);
  const source = orgs.items.find(org => org.code === "packing");
  const target = orgs.items.find(org => org.code === "inspection");
  const { id } = users.items[0];
  const move = { sourceOrgId: source.id, sourceOrgCode: source.code, targetOrgId: target.id, targetOrgCode: target.code };
  async function preview() {
    const { previewOrganizationMemberTransfer: rows } = await supervisor.graphql(`query($request: PreviewOrganizationMemberTransferRequest!) {
      previewOrganizationMemberTransfer(request: $request) { userId revision before after }
    }`, { request: { ...move, userIds: [id] } });
    assert.equal(rows.length, 1);
    assert.equal(rows[0].userId, id);
    assert.deepEqual(rows[0].before, [source.code]);
    assert.deepEqual(rows[0].after, [target.code]);
    return { ...move, members: [{ id, revision: rows[0].revision }] };
  }

  const submit = `mutation($request: TransferOrganizationMembersRequest!) { transferOrganizationMembers(request: $request) }`;
  const before = await rosters(supervisor);
  assert.deepEqual(before, { packing: ["forklift", "sorter"], inspection: [] });
  const request = await preview();
  // The first request on the other instance after each commit is the already-previewed write.
  for (const allow of [false, true]) {
    await setTransferLimit(host, allow);
    const rejected = await supervisor.execute(submit, { request }, 403);
    assert.equal(rejected.errors?.[0]?.extensions.code, "AUTH_NOT_AUTHORIZED");
    assert.deepEqual(rejected.errors[0].path, ["transferOrganizationMembers"]);
    assert.deepEqual(await rosters(supervisor), before);
    assert.deepEqual(await rosters(admin), before);
    const { myPermissions } = await admin.graphql("query { myPermissions }");
    assert.equal(myPermissions.includes(transfer), allow);
  }

  const { userPermissionDetails } = await admin.graphql(`query($userId: String!) {
    userPermissionDetails(userId: $userId) { permissionRevision }
  }`, { userId: supervisor.id });
  const { authorize } = await admin.graphql("mutation($request: AuthorizeRequest!) { authorize(request: $request) }", {
    request: { target: supervisor.id, authorizeTargetType: "User", allowedPermissions: [transfer],
      permissionRevision: userPermissionDetails.permissionRevision },
  });
  assert.equal(authorize, true);
  const result = await supervisor.graphql(submit, { request: await preview() });
  assert.equal(result.transferOrganizationMembers, true);
  const after = await rosters(admin);
  assert.deepEqual(after, { packing: ["sorter"], inspection: ["forklift"] });
  assert.deepEqual(await rosters(supervisor), after);
  t.diagnostic(JSON.stringify({ before, after, tenant: "dispatch", user: id }));
}
