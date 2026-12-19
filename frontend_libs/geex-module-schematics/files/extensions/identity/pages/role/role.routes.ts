import { canLeaveGeexEdit } from "@geexcode/geex-angular";
import { inject } from "@angular/core";
import { Router, Routes } from "@angular/router";
import { aclCanActivate, ACLService } from "@delon/acl";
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
    path: "edit/:id", component: RoleEditComponent, canDeactivate: [canLeaveGeexEdit],
    canActivate: [
      aclCanActivate,
      () => inject(ACLService).can([AppPermission.identity_mutation_editRole, AppPermission.authorization_mutation_authorize])
        || inject(Router).parseUrl("/exception/403"),
    ],
    data: {
      pageIcon: "edit",
      tab: { reuse: "path" },
      guard: AppPermission.identity_query_roles,
      guard_url: "/exception/403",
    },
  },
];
