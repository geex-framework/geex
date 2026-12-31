import { canLeaveGeexEdit } from "@geexcode/geex-angular";
import { Routes } from "@angular/router";
import { aclCanActivate } from "@delon/acl";
import { AppPermission } from "@/gql";

import { UserEditPage } from "./edit.page";
import { UserListPage } from "./list.page";

export const userRoutes: Routes = [
  {
    path: "", component: UserListPage, canActivate: [aclCanActivate],
    data: { guard: AppPermission.identity_query_users, guard_url: "/exception/403" },
  },
  { path: "list", redirectTo: "", pathMatch: "full" },
  {
    path: "edit", component: UserEditPage, canActivate: [aclCanActivate], canDeactivate: [canLeaveGeexEdit],
    data: { pageIcon: "edit", guard: AppPermission.identity_mutation_createUser, guard_url: "/exception/403" },
  },
  {
    path: "edit/:id", component: UserEditPage, canActivate: [aclCanActivate], canDeactivate: [canLeaveGeexEdit],
    data: {
      pageIcon: "edit",
      tab: { reuse: "path" },
      guard: { mode: "allOf", role: [AppPermission.identity_query_users, AppPermission.identity_mutation_editUser] },
      guard_url: "/exception/403",
    },
  },
];
