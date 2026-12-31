import { Routes } from "@angular/router";
import { multiTenantEnabledCanMatch, tenantPermissions } from "@geexcode/geex-extensions-multi-tenant";
import { aclCanActivate } from "@delon/acl";

import { TenantListComponent } from "./tenant-list.page";

export const multiTenantListRoutes: Routes = [
  {
    path: "", component: TenantListComponent, canMatch: [multiTenantEnabledCanMatch], canActivate: [aclCanActivate],
    data: { guard: tenantPermissions.query, guard_url: "/exception/403" },
  },
];
