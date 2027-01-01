import { Injector, signal } from "@angular/core";
import { Apollo, type ApolloBase, gql, type TypedDocumentNode } from "apollo-angular";
import { CookieService } from "@delon/util";
import { firstValueFrom } from "rxjs";
import { GeexModuleActivation, guardedSignal, SilentApollo } from "@geexcode/geex-angular";
import type { Tenant, MultiTenantModule, TenantSelection } from "./multi-tenant.types";

const GQL_CHECK_TENANT: TypedDocumentNode<{ checkTenant: Tenant | null }, { code: string }> = gql`mutation checkTenant($code: String!) { checkTenant(code: $code) { code name isEnabled } }`;

export function createMultiTenantModule(injector: Injector): MultiTenantModule {
  const activation = injector.get(GeexModuleActivation);
  const enabled = activation.enabled("multiTenant");
  const current = signal<Tenant | null>(null);
  const selection = signal<TenantSelection>({ code: "", status: "checking" });
  const cookies = injector.get(CookieService);
  let initialized = false;
  let initial: Promise<void> | undefined;
  let generation = 0;
  let switchRequest = 0;

  const silent = () => injector.get(SilentApollo, null) ?? injector.get(Apollo);

  async function checkTenant(code: string, client: ApolloBase): Promise<Tenant | null> {
    const result = await firstValueFrom(client.mutate({
      mutation: GQL_CHECK_TENANT, variables: { code }, fetchPolicy: "no-cache", errorPolicy: "none",
    }));
    if (result.error || result.data?.checkTenant === undefined) throw result.error ?? new Error("Incomplete tenant check");
    const tenant = result.data.checkTenant;
    return tenant?.code === code ? tenant : null;
  }

  async function resolve(code: string): Promise<Exclude<TenantSelection, { status: "checking" }>> {
    if (code === "") return { code, status: "host" };
    try {
      // The selector and recovery page own the user-facing error for this check.
      const tenant = await checkTenant(code, silent());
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

  async function initialize(request: number) {
    if (!enabled()) await activation.load();
    if (request !== generation) return;
    const code = enabled() ? cookies.get("__tenant") || "" : "";
    selection.set({ code, status: "checking" });
    const value = await resolve(code);
    if (request === generation) apply(value);
  }

  return {
    enabled,
    selection: selection.asReadonly(),
    current: guardedSignal(current.asReadonly(), () => initialized),
    ready: () => selection().status === "active" || selection().status === "host",
    async loadTenantData(code) {
      await activation.load();
      return enabled() ? checkTenant(code, injector.get(Apollo)) : null;
    },
    init(force = false) {
      if (!initial || force) {
        const request = ++generation;
        initial = initialize(request).catch(error => {
          if (request === generation) initial = undefined;
          throw error;
        });
      }
      return initial;
    },
    async switchTenant(code: string) {
      const request = ++switchRequest;
      if (!enabled()) await activation.load();
      if (!enabled()) return "unavailable";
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
