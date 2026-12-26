export function approvalListFilter({ filterText, filterOrgCodes }: { filterText: string; filterOrgCodes: string[] }) {
  if (!filterText && !filterOrgCodes?.length) return undefined;
  return {
    name: filterText ? { contains: filterText } : undefined,
    orgCode: filterOrgCodes?.length ? { in: filterOrgCodes } : undefined,
  };
}
