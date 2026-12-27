import { Injector, signal } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { CookieService } from "@delon/util";
import { firstValueFrom } from "rxjs";
import { guardedSignal } from "@geexcode/geex-angular";
import type { Tenant, MultiTenantModule, TenantSelection } from "./multi-tenant.types";

const GQL_CHECK_TENANT: TypedDocumentNode<{ checkTenant: Tenant | null }, { code: string }> = gql`mutation checkTenant($code: String!) { checkTenant(code: $code) { code name isEnabled } }`;

export function createMultiTenantModule(injector: Injector): MultiTenantModule {
  const current = signal<Tenant | null>(null);
  const selection = signal<TenantSelection>({ code: "", status: "checking" });
  const cookies = injector.get(CookieService);
  let initialized = false;
  let initial: Promise<void> | undefined;
  let generation = 0;
  let switchRequest = 0;

  async function loadTenantData(code: string): Promise<Tenant | null> {
    const result = await firstValueFrom(injector.get(Apollo).mutate({
      mutation: GQL_CHECK_TENANT, variables: { code }, fetchPolicy: "no-cache", errorPolicy: "none",
    }));
    if (result.error || result.data?.checkTenant === undefined) throw result.error ?? new Error("Incomplete tenant check");
    const tenant = result.data.checkTenant;
    return tenant?.code === code ? tenant : null;
  }

  async function resolve(code: string): Promise<Exclude<TenantSelection, { status: "checking" }>> {
    if (code === "") return { code, status: "host" };
    try {
      const tenant = await loadTenantData(code);
      if (!tenant) return { code, status: "invalid" };
      if (!tenant.isEnabled) return { code, status: "disabled" };
      return { code, status: "active", tenant };
    } catch {
      return { code, status: "unavailable" };
    }
  }

  function apply(value: TenantSelection) {
    current.set(value.status === "active" ? value.tenant : null);
    selection.set(value);
    initialized = true;
  }

  return {
    selection: selection.asReadonly(),
    current: guardedSignal(current.asReadonly(), () => initialized),
    ready: () => selection().status === "active" || selection().status === "host",
    loadTenantData,
    init(force = false) {
      if (!initial || force) {
        const code = cookies.get("__tenant") || "";
        const request = ++generation;
        selection.set({ code, status: "checking" });
        initial = resolve(code).then(value => {
          if (request === generation) apply(value);
        });
      }
      return initial;
    },
    async switchTenant(code: string) {
      const request = ++switchRequest;
      const target = await resolve(code);
      if (request !== switchRequest) return "superseded";
      if (target.status !== "host" && target.status !== "active") return target.status;
      if ((cookies.get("__tenant") || "") !== target.code) {
        const parts = location.hostname.split(".");
        const domain = parts.length > 2 && !parts.every(part => /^\d+$/.test(part)) ? parts.slice(1).join(".") : location.hostname;
        cookies.put("__tenant", target.code, { secure: false, SameSite: "lax", HttpOnly: false, domain });
        if ((cookies.get("__tenant") || "") !== target.code) return "unavailable";
      }
      generation++;
      apply(target);
      initial = Promise.resolve();
      return "applied";
    },
  };
}
