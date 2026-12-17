import type { Menu } from "@delon/theme";

export const menuContribution: Menu[] = [
  {
    text: "后台任务",
    i18n: "BackgroundJob.title",
    icon: "anticon-schedule",
    link: "/background-job",
    acl: "BackgroundJob_query_jobState",
  },
];
