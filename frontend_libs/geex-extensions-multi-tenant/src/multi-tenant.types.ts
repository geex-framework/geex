import type { WritableSignal } from "@angular/core";
import type { GeexModule } from "@geexcode/geex-angular";

export interface Tenant {
  code: string;
  name: string;
  isEnabled: boolean;
}

/** @deprecated Use `Tenant`; alias for host `ITenant` compatibility. */
export type ITenant = Tenant;

export interface MultiTenantModule extends GeexModule<{
  current: WritableSignal<Tenant | null>;
  loadTenantData(code: string): Promise<Tenant | null>;
  switchTenant(targetTenantCode: string): void;
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    multiTenant: MultiTenantModule;
  }
}
