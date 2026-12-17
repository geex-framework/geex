import { EnvironmentProviders, InjectionToken, Injector, makeEnvironmentProviders } from "@angular/core";
import {
  GEEX_SUPER_ADMIN_USER_ID,
  provideGeexApolloTypePolicies,
  provideGeexModuleContribution,
  type GeexTypePolicies,
} from "@geexcode/geex-angular";
import { createIdentityModule } from "./identity.module";
import {
  GEEX_DEFAULT_SUPER_ADMIN_USER_ID,
  type IdentityModule,
  type IdentityModuleDeps,
  type IdentityModuleDepsFactory,
} from "./types";

export interface GeexIdentityOptions {
  readonly createIdentityModule?: (
    injector: Injector,
    dependencies: IdentityModuleDepsFactory,
  ) => IdentityModule;
  readonly superAdminUserId?: string;
}

export const GEEX_IDENTITY_OPTIONS = new InjectionToken<Readonly<GeexIdentityOptions>>(
  "GEEX_IDENTITY_OPTIONS",
);

export function geexIdentityTypePolicies(): GeexTypePolicies {
  return {
    User: { keyFields: ["id"] },
    // Codes are tenant-local. Keep projections without an id embedded in their owner.
    Org: { keyFields: (org: Readonly<Record<string, unknown>>) => org["id"] == null ? false : ["id"] },
  };
}

export function provideGeexIdentity(
  options: Readonly<GeexIdentityOptions> = {},
): EnvironmentProviders {
  return makeEnvironmentProviders([
    { provide: GEEX_IDENTITY_OPTIONS, useValue: options },
    {
      provide: GEEX_SUPER_ADMIN_USER_ID,
      useValue: options.superAdminUserId ?? GEEX_DEFAULT_SUPER_ADMIN_USER_ID,
    },
    provideGeexModuleContribution({
      createModules: ({ injector, modules }) => {
        const multiTenant = modules["multiTenant"];
        const authentication = modules["authentication"];
        if (!multiTenant || !authentication) {
          throw new Error(
            "provideGeexMultiTenant() and provideGeexAuthentication() must be registered before provideGeexIdentity()",
          );
        }
        const identity = (options.createIdentityModule ?? createIdentityModule)(
          injector,
          () => ({ multiTenant, authentication } as unknown as IdentityModuleDeps),
        );
        return { identity };
      },
    }),
    provideGeexApolloTypePolicies(geexIdentityTypePolicies),
  ]);
}
