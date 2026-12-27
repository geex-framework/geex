import type { Org } from "./types";

type OrgKey = Pick<Org, "code" | "tenantCode">;

export function isInOrgBranch(root: OrgKey, candidate: OrgKey): boolean {
  return (root.tenantCode ?? "") === (candidate.tenantCode ?? "")
    && (candidate.code === root.code || candidate.code.startsWith(root.code + "."));
}

/** Pair each visible organization with its closest visible ancestor in the same tenant. */
export function withOrgParents<T extends OrgKey>(orgs: readonly T[]): { org: T; parent: T | undefined }[] {
  const tenants = new Map<string, Map<string, T>>();
  for (const org of orgs) {
    const tenant = org.tenantCode ?? "";
    let byCode = tenants.get(tenant);
    if (!byCode) {
      byCode = new Map();
      tenants.set(tenant, byCode);
    }
    byCode.set(org.code, org);
  }
  return orgs.map(org => {
    const byCode = tenants.get(org.tenantCode ?? "")!;
    for (let dot = org.code.lastIndexOf("."); dot > 0; dot = org.code.lastIndexOf(".", dot - 1)) {
      const parent = byCode.get(org.code.slice(0, dot));
      if (parent) return { org, parent };
    }
    return { org, parent: undefined };
  });
}
