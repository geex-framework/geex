import { canLeaveGeexEdit } from "@geexcode/geex-angular";
import { Routes } from "@angular/router";

import { UserEditPage } from "./edit.page";
import { UserListPage } from "./list.page";

export const userRoutes: Routes = [
  { path: "", component: UserListPage },
  { path: "list", redirectTo: "", pathMatch: "full" },
  { path: "edit", data: { pageIcon: "edit" }, component: UserEditPage, canDeactivate: [canLeaveGeexEdit] },
  { path: "edit/:id", data: { pageIcon: "edit" }, component: UserEditPage, canDeactivate: [canLeaveGeexEdit] },
];
