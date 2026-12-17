import { canLeaveGeexEdit } from "@geexcode/geex-angular";
import { Routes } from "@angular/router";

import { RoleEditComponent } from "./edit.page";
import { RoleListComponent } from "./list.page";

export const roleRoutes: Routes = [
  { path: "", component: RoleListComponent },
  { path: "edit", data: { pageIcon: "edit" }, component: RoleEditComponent, canDeactivate: [canLeaveGeexEdit] },
  { path: "edit/:id", data: { pageIcon: "edit" }, component: RoleEditComponent, canDeactivate: [canLeaveGeexEdit] },
];
