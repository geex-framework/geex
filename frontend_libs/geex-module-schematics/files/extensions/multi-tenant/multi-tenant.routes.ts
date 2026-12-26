import { Routes } from "@angular/router";

export const multiTenantRoutes: Routes = [
  {
    path: "",
    loadChildren: () => import("./pages/multi-tenant-list.routes").then(m => m.multiTenantListRoutes),
  },
];
