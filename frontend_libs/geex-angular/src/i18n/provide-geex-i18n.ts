import { importProvidersFrom, inject, provideEnvironmentInitializer, type EnvironmentProviders, type Provider } from "@angular/core";
import { ALAIN_I18N_TOKEN } from "@delon/theme";
import { TranslateLoader, TranslateModule } from "@ngx-translate/core";

import { GEEX_I18N, GEEX_I18N_SERVICE } from "../delon/tokens";
import { geexI18nPacks } from "./geex-i18n-packs";
import { GeexI18nService, I18N } from "./geex-i18n.service";
import { GeexTranslateLoader } from "./geex-translate-loader";
import { mergeGeexI18nPacks } from "./merge-i18n-packs";
import { GEEX_I18N_PACKS } from "./tokens";

export interface GeexI18nProvideOptions {
  fallbackLang?: string;
}

/**
 * Register kiwi packs + GeexI18nService + Alain/ngx-translate wiring.
 */
export function provideGeexI18n(
  packs: Record<string, Record<string, unknown>>,
  options: GeexI18nProvideOptions = {},
): Array<Provider | EnvironmentProviders> {
  return [
    { provide: GEEX_I18N_PACKS, useValue: mergeGeexI18nPacks(geexI18nPacks, packs) },
    GeexI18nService,
    { provide: GEEX_I18N_SERVICE, useExisting: GeexI18nService },
    { provide: GEEX_I18N, useValue: I18N },
    provideEnvironmentInitializer(() => { inject(GeexI18nService); }),
    { provide: ALAIN_I18N_TOKEN, useExisting: GeexI18nService },
    importProvidersFrom(
      TranslateModule.forRoot({
        loader: {
          provide: TranslateLoader,
          useClass: GeexTranslateLoader,
        },
        fallbackLang: options.fallbackLang ?? "en",
      }),
    ),
  ];
}
