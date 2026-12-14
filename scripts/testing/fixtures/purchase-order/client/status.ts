import { PurchaseStatus } from "@/gql";

export const statusLabel: Record<PurchaseStatus, string> = {
  [PurchaseStatus.Draft]: "草稿",
  [PurchaseStatus.Submitted]: "待审批",
  [PurchaseStatus.Rejected]: "已驳回",
  [PurchaseStatus.Approved]: "已通过",
};
