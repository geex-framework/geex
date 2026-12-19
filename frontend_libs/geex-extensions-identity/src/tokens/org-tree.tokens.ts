import { InjectionToken } from "@angular/core";
import type { Org, User } from "../types";
import { isInOrgBranch } from "../org-hierarchy";

export type GeexOrgOwnershipFilterFn = <T extends Pick<Org, "code" | "tenantCode">>(orgs: T[], user: User | null) => T[];

export function createDefaultGeexOrgOwnershipFilter(): GeexOrgOwnershipFilterFn {
  return (orgs, user) => orgs.filter(ancestor => user?.orgs.some(member => isInOrgBranch(ancestor, member)));
}

export const GEEX_ORG_OWNERSHIP_FILTER = new InjectionToken<GeexOrgOwnershipFilterFn>(
  "GEEX_ORG_OWNERSHIP_FILTER",
  {
    providedIn: "root",
    factory: createDefaultGeexOrgOwnershipFilter,
  },
);
