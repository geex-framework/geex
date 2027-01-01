import { geex, type GeexMenuItem, moduleEnabledGuard } from "@geexcode/geex-angular";
import { tenantPermissions } from "./tenant-management";

export const multiTenantEnabledCanMatch = moduleEnabledGuard(() => geex.multiTenant.enabled());

export function isTenantMenuVisible(item: GeexMenuItem): boolean {
  if (geex.multiTenant.enabled()) return true;
  // Saved menus can predate the module template or use the Platform route.
  return !/^\/?(?:multi-tenant|tenant|settings\/tenant)(?:[\/?#;]|$)/.test(item.link ?? "") &&
    item["acl"] !== tenantPermissions.query &&
    item["i18n"] !== "Common.menu.multiTenant" && item["i18n"] !== "Common.menu.tenant";
}
