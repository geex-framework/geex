import { Routes } from "@angular/router";
import { aclCanActivate } from "@delon/acl";
import { AppPermission } from "@/gql";
import { BackgroundJobListPage } from "./job-state-list.page";

export const backgroundJobPagesRoutes: Routes = [
  {
    path: "", component: BackgroundJobListPage, canActivate: [aclCanActivate],
    data: { guard: AppPermission.BackgroundJob_query_jobState, guard_url: "/exception/403" },
  },
];
