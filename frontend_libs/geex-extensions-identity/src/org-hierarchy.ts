import type { Org } from "./types";

type OrgKey = Pick<Org, "code" | "tenantCode">;

export function isInOrgBranch(root: OrgKey, candidate: OrgKey): boolean {
  return (root.tenantCode ?? "") === (candidate.tenantCode ?? "")
    && (candidate.code === root.code || candidate.code.startsWith(root.code + "."));
}
