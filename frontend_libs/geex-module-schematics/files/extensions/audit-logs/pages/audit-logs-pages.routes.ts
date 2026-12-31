import { Routes } from "@angular/router";
import { aclCanActivate } from "@delon/acl";
import { AppPermission } from "@/gql";
import { AuditLogsListPage } from "./audit-logs-list.page";

export const auditLogsPagesRoutes: Routes = [
  {
    path: "", component: AuditLogsListPage, canActivate: [aclCanActivate],
    data: { guard: AppPermission.AuditLogs_query_auditLogs, guard_url: "/exception/403" },
  },
];
