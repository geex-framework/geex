import type { Signal } from "@angular/core";
import type { GeexModule, TenantIssue } from "@geexcode/geex-angular";

export type { TenantIssue } from "@geexcode/geex-angular";

export interface Tenant {
  code: string;
  name: string;
  isEnabled: boolean;
}

/** @deprecated Use `Tenant`; alias for host `ITenant` compatibility. */
export type ITenant = Tenant;

export type TenantSelection =
  | { status: "host"; code: "" }
  | { status: "active"; code: string; tenant: Tenant }
  | { status: "checking"; code: string }
  | { status: TenantIssue; code: string };

export interface MultiTenantModule extends GeexModule<{
  enabled: Signal<boolean>;
  current: Signal<Tenant | null>;
  selection: Signal<TenantSelection>;
  ready(): boolean;
  loadTenantData(code: string): Promise<Tenant | null>;
  switchTenant(targetTenantCode: string): Promise<"applied" | "superseded" | TenantIssue>;
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    multiTenant: MultiTenantModule;
  }
}
