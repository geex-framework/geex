import { canLeaveGeexEdit } from "@geexcode/geex-angular";
import { Routes } from "@angular/router";
import { aclCanActivate } from "@delon/acl";
import { AppPermission } from "@/gql";

import { RoleEditComponent } from "./edit.page";
import { RoleListComponent } from "./list.page";

export const roleRoutes: Routes = [
  {
    path: "", component: RoleListComponent, canActivate: [aclCanActivate],
    data: { guard: AppPermission.identity_query_roles, guard_url: "/exception/403" },
  },
  {
    path: "edit", component: RoleEditComponent, canActivate: [aclCanActivate], canDeactivate: [canLeaveGeexEdit],
    data: { pageIcon: "edit", guard: AppPermission.identity_mutation_createRole, guard_url: "/exception/403" },
  },
  {
    path: "edit/:id", component: RoleEditComponent, canActivate: [aclCanActivate], canDeactivate: [canLeaveGeexEdit],
    data: {
      pageIcon: "edit",
      guard: { mode: "allOf", role: [AppPermission.identity_query_roles, AppPermission.identity_mutation_editRole] },
      guard_url: "/exception/403",
    },
  },
];
