import type { Menu } from "@delon/theme";

export const menuContribution: Menu[] = [
  {
    text: "租户配置",
    i18n: "Common.menu.multiTenant",
    icon: "anticon-control",
    link: "/multi-tenant",
    acl: "multiTenant_query_tenants",
  },
];
