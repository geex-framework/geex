import { CanMatchFn } from "@angular/router";
import { inject } from "@angular/core";
import { geex, GEEX_SUPER_ADMIN_USER_ID } from "@geexcode/geex-angular";

export const mockingEnabledCanMatch: CanMatchFn = () =>
  geex.mocking.getCapabilities().then(capabilities => capabilities.enabled);

export const mockingSuperAdminCanMatch: CanMatchFn = async () => {
  const superAdminId = inject(GEEX_SUPER_ADMIN_USER_ID);
  const result = await geex.mocking.getCapabilities();
  return result.enabled && result.management && geex["authentication"].user()?.id === superAdminId;
};
