import {
  EnvironmentProviders,
  InjectionToken,
  Injector,
  importProvidersFrom,
  makeEnvironmentProviders,
} from "@angular/core";
import { GEEX_LOGIN_PATH, provideGeexModuleContribution } from "@geexcode/geex-angular";
import { OAuthModule, OAuthStorage } from "angular-oauth2-oidc";
import { createAuthenticationModule } from "./authentication.module";
import type { AuthenticationModule } from "./authentication.types";
import { GeexOAuthStorage } from "./geex-oauth-storage";

export interface GeexAuthenticationOptions {
  readonly createAuthenticationModule?: (injector: Injector) => AuthenticationModule;
  readonly loginPath?: string;
  readonly oauthStorage?: () => OAuthStorage;
}

export const GEEX_AUTHENTICATION_OPTIONS = new InjectionToken<Readonly<GeexAuthenticationOptions>>(
  "GEEX_AUTHENTICATION_OPTIONS",
);

export function provideGeexAuthentication(
  options: Readonly<GeexAuthenticationOptions> = {},
): EnvironmentProviders {
  return makeEnvironmentProviders([
    { provide: GEEX_AUTHENTICATION_OPTIONS, useValue: options },
    ...(options.loginPath ? [{ provide: GEEX_LOGIN_PATH, useValue: options.loginPath }] : []),
    importProvidersFrom(OAuthModule.forRoot()),
    {
      provide: GeexOAuthStorage,
      useFactory: () => new GeexOAuthStorage(options.oauthStorage?.() ?? localStorage, sessionStorage),
    },
    { provide: OAuthStorage, useExisting: GeexOAuthStorage },
    provideGeexModuleContribution({
      createModules: ({ injector }) => ({
        authentication: (options.createAuthenticationModule ?? createAuthenticationModule)(injector),
      }),
    }),
  ]);
}
