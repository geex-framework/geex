import { Injector, signal } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { firstValueFrom } from "rxjs";
import { Geex, guardedSignal, type GeexModule } from "@geexcode/geex-angular";
import type { SettingItem, SettingsModule } from "./settings.types";

const GQL_ACTIVE_SETTINGS: TypedDocumentNode<{ activeSettings: Array<SettingItem & { id: string }> }, Record<string, never>> = gql`query activeSettings { activeSettings { id name value } }`;

/** Keep a personal override personal. Otherwise write at the current management scope. */
export function settingWriteTarget<T extends string>(
  setting: { scope: T; scopedKey?: string | null; validScopes: readonly T[] },
  scopes: { Global: T; Tenant: T; User: T },
  tenantCode?: string | null,
  userId?: string | null,
): { scope: T; scopedKey: string | null } | undefined {
  const scope = setting.scope === scopes.User ? scopes.User : tenantCode ? scopes.Tenant : scopes.Global;
  if (!setting.validScopes.includes(scope)) return;
  if (scope === scopes.User) {
    if (!userId || setting.scopedKey !== userId) return;
    return { scope, scopedKey: userId };
  }
  return { scope, scopedKey: tenantCode || null };
}

export function createSettingsModule(injector: Injector): SettingsModule {
  const _settingsSignal = signal<SettingItem[]>([]);
  let _initialized = false;
  let generation = 0;
  let _initPromise: Promise<void> | null = null;
  const module = {
    settings: guardedSignal(_settingsSignal, () => _initialized),
    init: (force = false) => {
      if (force || !_initPromise) {
        const request = ++generation;
        _initPromise = (async () => {
          try {
            const authentication = injector.get(Geex)["authentication"] as GeexModule<{ user(): unknown }> | undefined;
            await authentication?.init();
            if (request !== generation) return;
            if (!authentication?.user()) {
              _settingsSignal.set([]);
              _initialized = true;
              _initPromise = null;
              return;
            }
            const res = await firstValueFrom(
              injector.get(Apollo).query({ query: GQL_ACTIVE_SETTINGS, fetchPolicy: "no-cache", errorPolicy: "none" }),
            );
            if (!Array.isArray(res.data?.activeSettings)) throw new Error("Missing active settings.");
            if (request !== generation) return;
            _initialized = true;
            _settingsSignal.set(res.data.activeSettings);
          } catch (err) {
            if (request !== generation) return;
            _initPromise = null;
            console.error(err);
          }
        })();
      }
      return _initPromise;
    },
  };
  return module as SettingsModule;
}
