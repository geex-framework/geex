import { Injector, signal } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { CookieService } from "@delon/util";
import { firstValueFrom } from "rxjs";
import { guardedSignal } from "@geexcode/geex-angular";
import type { Tenant, MultiTenantModule } from "./multi-tenant.types";

const GQL_CHECK_TENANT: TypedDocumentNode<{ checkTenant: Tenant | null }, { code: string }> = gql`mutation checkTenant($code: String!) { checkTenant(code: $code) { id code name isEnabled createdOn } }`;

export function createMultiTenantModule(injector: Injector): MultiTenantModule {
  const _current = signal<Tenant | null>(null);
  let _initialized = false;
  let _initPromise: Promise<void> | null = null;
  const module = {
    init: (force = false) => {
      if (force) {
        _initPromise = null;
        _initialized = false;
      }
      if (!_initPromise) {
        _initPromise = (async () => {
          try {
            const tenantCode = injector.get(CookieService).get("__tenant");
            if (tenantCode) {
              const tenantData = await module.loadTenantData(tenantCode);
              _current.set(tenantData ?? null);
            }
            _initialized = true;
          } catch (err) {
            console.error(err);
          }
        })();
      }
      return _initPromise;
    },
    current: guardedSignal(_current, () => _initialized),
    async loadTenantData(code: string): Promise<Tenant | null> {
      const res = await firstValueFrom(
        injector.get(Apollo).mutate({ mutation: GQL_CHECK_TENANT, variables: { code }, errorPolicy: "none" }),
      );
      const tenant = res.data?.checkTenant;
      return tenant?.code === code ? tenant : null;
    },
    switchTenant(targetTenantCode: string) {
      const domainParts = location.hostname.split(".");
      if (domainParts.length > 2) {
        domainParts.shift();
      }
      const rootDomain = domainParts.join(".");
      injector.get(CookieService).put("__tenant", targetTenantCode, {
        secure: false,
        SameSite: "lax",
        HttpOnly: false,
        domain: rootDomain,
      });
    },
  };
  return module as MultiTenantModule;
}
