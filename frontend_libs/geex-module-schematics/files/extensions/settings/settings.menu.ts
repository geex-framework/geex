import type { Menu } from "@delon/theme";

export const menuContribution: Menu[] = [
  {
    text: "系统设置",
    i18n: "Common.menu.settings",
    icon: "anticon-tool",
    children: [{ text: "系统参数", i18n: "Settings.listTitle", link: "/settings" }],
  },
];
