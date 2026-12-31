import { signal } from "@angular/core";

import type { GeexI18n } from "../delon/tokens";
import { geexI18nPacks } from "./geex-i18n-packs";

export const currentDictionary = signal<object>(geexI18nPacks["zh-cn"]);

// Reading the signal inside the proxy also invalidates computed columns and zoneless views.
export const I18N = new Proxy({} as GeexI18n, {
  get(_target, prop) {
    const dictionary = currentDictionary();
    const value = Reflect.get(dictionary, prop);
    return typeof value === "function" ? value.bind(dictionary) : value;
  },
});
