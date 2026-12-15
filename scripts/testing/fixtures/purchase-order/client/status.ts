import { I18N } from "@geexcode/geex-angular";
import { PurchaseStatus } from "@/gql";

export const statusLabel: Record<PurchaseStatus, string> = {
  get [PurchaseStatus.Draft]() { return I18N.Purchasing.order.states.Draft; },
  get [PurchaseStatus.Submitted]() { return I18N.Purchasing.order.states.Submitted; },
  get [PurchaseStatus.Rejected]() { return I18N.Purchasing.order.states.Rejected; },
  get [PurchaseStatus.Approved]() { return I18N.Purchasing.order.states.Approved; },
};
