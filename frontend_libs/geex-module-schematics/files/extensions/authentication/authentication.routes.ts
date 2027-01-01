import { Routes } from "@angular/router";

export const authenticationRoutes: Routes = [
  {
    path: "",
    loadChildren: () => import("./pages/authentication.routes").then(m => m.authenticationPagesRoutes),
  },
];
