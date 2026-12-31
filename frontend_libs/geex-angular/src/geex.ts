import { InjectionToken, Injector, runInInjectionContext } from "@angular/core";
import type { GeexModuleContribution } from "./module-contribution";
import type { GeexModule } from "./modules";
import type { GeexModules } from "./modules";
import { createUiModule } from "./modules";

export type GeexOverrides<TExtensionModules extends Record<string, GeexModule> = Record<string, GeexModule>> = Partial<
  Omit<GeexModules<TExtensionModules>, "init">
>;

export type GeexExtensions<TExtensionModules extends Record<string, GeexModule> = Record<string, GeexModule>> =
  Partial<TExtensionModules>;

export let geex: GeexModules;
export let Geex = new InjectionToken<GeexModules>("Geex");

export function configGeex<TExtensionModules extends Record<string, GeexModule> = Record<string, never>>(
  injector: Injector,
  overrides: GeexOverrides<TExtensionModules> = {} as GeexOverrides<TExtensionModules>,
  contributions: readonly GeexModuleContribution[] = [],
) {
  runInInjectionContext(injector, () => {
    const modules = {
      ui: createUiModule(injector),
    } as GeexModules<TExtensionModules>;
    const moduleRecord = modules as unknown as Record<string, GeexModule>;

    for (const contribution of contributions) {
      const contributedModules = contribution.createModules({
        injector,
        modules,
      });
      for (const [name, module] of Object.entries(contributedModules)) {
        if (name === "init" || name in modules) {
          throw new Error(`Geex module "${name}" is already registered.`);
        }
        moduleRecord[name] = module;
      }
    }

    Object.assign(modules, overrides);

    type Results = { [K in keyof GeexModules<TExtensionModules>]: unknown };
    let pending: Promise<Results> | undefined;
    let initialized = new Map<string, unknown>();
    modules.init ??= (force = false) => {
      if (!force && pending) return pending;
      if (force) initialized = new Map();
      const completed = initialized;
      const entries = Object.entries(moduleRecord).filter(([key]) => key !== "init");
      const attempt = Promise.all(entries.map(async ([key, mod]) => {
        if (completed.has(key)) return [key, completed.get(key)];
        try {
          const value = await mod.init(force);
          completed.set(key, value);
          return [key, value];
        } catch (err) {
          console.error(err);
          return [key, null];
        }
      })).then(values => {
        if (pending === attempt && completed.size !== entries.length) pending = undefined;
        return Object.fromEntries(values) as Results;
      });
      pending = attempt;
      return attempt;
    };

    geex = modules;
  });
}
