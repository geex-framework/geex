import { canLeaveGeexEdit } from "@geexcode/geex-angular";
import { Routes } from "@angular/router";
import { resolveFavoriteTypes } from "@geexcode/geex-extensions-favorites";

import { ApprovalFlowTemplateEditPage } from "./edit/edit.page";
import { InboxDetailPage } from "./inbox/detail.page";
import { InboxEditPage } from "./inbox/edit.page";
import { InboxListPage } from "./inbox/list.page";
import { ApprovalFlowTemplateListPage } from "./list/list.page";
import { ApprovalTagsPage } from "./tags/tags.page";

export const approvalFlowsPagesRoutes: Routes = [
  { path: "tags", component: ApprovalTagsPage, canDeactivate: [canLeaveGeexEdit] },
  { path: "", component: ApprovalFlowTemplateListPage },
  { path: "edit", component: ApprovalFlowTemplateEditPage, canDeactivate: [canLeaveGeexEdit] },
  { path: "edit/:id", data: { tab: { reuse: "path" } }, component: ApprovalFlowTemplateEditPage, canDeactivate: [canLeaveGeexEdit] },
  { path: "inbox", component: InboxListPage, resolve: { favoriteTypes: resolveFavoriteTypes } },
  { path: "inbox/:id/edit", data: { tab: { reuse: "path" } }, component: InboxEditPage, canDeactivate: [canLeaveGeexEdit] },
  { path: "inbox/:id", data: { tab: { reuse: "path" } }, component: InboxDetailPage, canDeactivate: [canLeaveGeexEdit], resolve: { favoriteTypes: resolveFavoriteTypes } },
];
