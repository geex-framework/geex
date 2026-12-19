import { Routes } from "@angular/router";
import { aclCanActivate } from "@delon/acl";
import { AppPermission } from "@/gql";

import { OrgListComponent } from "./list.page";

export const orgRoutes: Routes = [
  {
    path: "", component: OrgListComponent, canActivate: [aclCanActivate],
    data: { guard: AppPermission.identity_query_orgs, guard_url: "/exception/403" },
  },
];
