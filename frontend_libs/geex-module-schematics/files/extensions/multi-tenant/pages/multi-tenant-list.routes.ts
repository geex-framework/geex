import { Routes } from "@angular/router";
import { aclCanActivate } from "@delon/acl";
import { AppPermission } from "@/gql";

import { TenantListComponent } from "./tenant-list.page";

export const multiTenantListRoutes: Routes = [
  {
    path: "", component: TenantListComponent, canActivate: [aclCanActivate],
    data: { guard: AppPermission.multiTenant_query_tenants, guard_url: "/exception/403" },
  },
];
