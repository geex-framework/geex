import type { Menu } from "@delon/theme";
import { AppPermission } from "@/gql";

export const menuContribution: Menu[] = [
  {
    text: "支付",
    i18n: "Payments.title",
    icon: "anticon-pay-circle",
    link: "/payments",
    acl: AppPermission.Payments_query_payments,
  },
];
