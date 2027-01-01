import assert from "node:assert/strict";
import { button, row } from "./harness.mjs";

export async function changeAvailability({ page, graphql }, id, enabled) {
  await row(page, "handoverclerk").getByText("编辑", { exact: true }).click();
  await page.getByText("待审批节点 1", { exact: true }).waitFor();
  await page.getByText("待办保留原归属, 不影响立即或定时停用.").waitFor();
  await page.locator("sf-boolean").filter({ hasText: "是否激活" }).getByRole("button").click();
  await button(page, "保存").click();
  await page.getByText("修改成功", { exact: true }).waitFor();
  const { users, userHandoverItems } = await graphql(`query($id: String!) {
    users(filter: { id: { eq: $id } }) { items { id isEnable } }
    userHandoverItems(userId: $id) { label count }
  }`, { id });
  assert.deepEqual(users.items, [{ id, isEnable: enabled }]);
  assert.deepEqual(userHandoverItems, [{ label: "pendingApprovals", count: 1 }]);
}
