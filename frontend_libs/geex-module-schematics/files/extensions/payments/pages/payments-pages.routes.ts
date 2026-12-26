import { Routes } from "@angular/router";
import { aclCanActivate } from "@delon/acl";
import { AppPermission } from "@/gql";
import { PaymentsListPage } from "./payments-list.page";

export const paymentsPagesRoutes: Routes = [
  {
    path: "", component: PaymentsListPage, canActivate: [aclCanActivate],
    data: { guard: AppPermission.Payments_query_payments, guard_url: "/exception/403" },
  },
];
