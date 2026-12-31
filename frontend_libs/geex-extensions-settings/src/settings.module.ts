import { Injector, signal } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { firstValueFrom } from "rxjs";
import { Geex, guardedSignal, type GeexModule } from "@geexcode/geex-angular";
import type { SettingItem, SettingsModule } from "./settings.types";

const GQL_ACTIVE_SETTINGS: TypedDocumentNode<{ activeSettings: Array<SettingItem & { id: string }> }, Record<string, never>> = gql`query activeSettings { activeSettings { id name value } }`;

type SettingsContext = {
  authentication?: GeexModule<{ user(): { id: string } | null | undefined }>;
  multiTenant?: GeexModule<{ selection(): { code: string } }>;
};

export function createSettingsModule(injector: Injector): SettingsModule {
  const values = signal<SettingItem[]>([]);
  const context = () => injector.get(Geex) as SettingsContext;
  function scope() {
    const { authentication, multiTenant } = context();
    return { userId: authentication?.user()?.id, tenant: multiTenant?.selection().code ?? "" };
  }

  let owner: ReturnType<typeof scope> | undefined;
  let generation = 0;
  let pending: Promise<void> | undefined;
  let stale = false;

  function isCurrent(snapshot = owner): boolean {
    if (!snapshot) return false;
    const active = scope();
    return snapshot.userId === active.userId && snapshot.tenant === active.tenant;
  }

  async function refresh(force: boolean, request: number): Promise<void> {
    // Let geex.init(true) start sibling refreshes even when settings was registered first.
    await Promise.resolve();
    if (request !== generation) return;
    const { authentication, multiTenant } = context();
    await Promise.all([authentication?.init(), multiTenant?.init()]);
    if (request !== generation) return;
    if (!isCurrent()) {
      owner = undefined;
      values.set([]);
    } else if (!force && !stale) return;

    const target = scope();
    if (!target.userId) {
      owner = target;
      return;
    }
    try {
      const res = await firstValueFrom(injector.get(Apollo).query({
        query: GQL_ACTIVE_SETTINGS, fetchPolicy: "no-cache", errorPolicy: "none",
        context: { queryDeduplication: false },
      }));
      if (request !== generation) return;
      if (!isCurrent(target)) throw new Error("Settings context changed during initialization.");
      if (!Array.isArray(res.data?.activeSettings)) throw new Error("Missing active settings.");
      owner = target;
      stale = false;
      values.set(res.data.activeSettings);
    } catch (err) {
      if (request !== generation) return;
      // Only a refresh in the same scope can fall back to an earlier snapshot.
      if (!isCurrent()) throw err;
      stale = true;
      console.error(err);
    }
  }

  return {
    settings: guardedSignal(values, isCurrent),
    init(force = false) {
      if (!pending || force) {
        const request = ++generation;
        pending = refresh(force, request).finally(() => {
          if (request === generation) pending = undefined;
        });
      }
      return pending;
    },
  };
}
