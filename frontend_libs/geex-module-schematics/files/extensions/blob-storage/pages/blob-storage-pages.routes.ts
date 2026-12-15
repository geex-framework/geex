import { canLeaveGeexEdit } from "@geexcode/geex-angular";
import { Routes } from "@angular/router";

export const blobStoragePagesRoutes: Routes = [
  { path: "", loadComponent: () => import("./list/list.page").then(m => m.BlobStorageListPage) },
  { path: "edit", canDeactivate: [canLeaveGeexEdit], loadComponent: () => import("./edit/edit.page").then(m => m.BlobStorageEditPage) },
];
