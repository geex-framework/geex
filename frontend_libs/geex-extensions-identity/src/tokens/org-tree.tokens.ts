import { InjectionToken } from "@angular/core";
import { inject } from "@angular/core";
import { deepCopy } from "@delon/util";
import { GEEX_SUPER_ADMIN_USER_ID } from "@geexcode/geex-angular";
import type { Org, User } from "../types";
import { isInOrgBranch } from "../org-hierarchy";

export type GeexOrgOwnershipFilterFn = <T extends Pick<Org, "code" | "tenantCode">>(orgs: T[], user: User | null) => T[];

export function createDefaultGeexOrgOwnershipFilter(superAdminUserId: string): GeexOrgOwnershipFilterFn {
  return (orgs, user) => {
    if (!user) {
      return [];
    }
    if (user.id === superAdminUserId) {
      return deepCopy(orgs);
    }
    return orgs.filter(ancestor => user.orgs?.some(member => isInOrgBranch(ancestor, member)));
  };
}

export const GEEX_ORG_OWNERSHIP_FILTER = new InjectionToken<GeexOrgOwnershipFilterFn>(
  "GEEX_ORG_OWNERSHIP_FILTER",
  {
    providedIn: "root",
    factory: () => createDefaultGeexOrgOwnershipFilter(inject(GEEX_SUPER_ADMIN_USER_ID)),
  },
);
