import { Injector, signal } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { OAuthService } from "angular-oauth2-oidc";
import type { User } from "@geexcode/geex-extensions-identity";
import { firstValueFrom, map } from "rxjs";
import { guardedSignal } from "@geexcode/geex-angular";
import type { AuthenticationModule } from "./authentication.types";

const GQL_CURRENT_USER: TypedDocumentNode<{ currentUser: User | null }, Record<string, never>> = gql`
  query currentUser {
    currentUser {
      id
      username
      nickname
      phoneNumber
      email
      isEnable
      createdOn
      ... on IUser {
        roleNames
        roleIds
        permissions
        orgCodes
        avatarFileId
        orgs {
          ... on Org { tenantCode }
          allParentOrgs {
            ... on Org { tenantCode }
            code
            name
          }
          name
          code
        }
        claims {
          claimType
          claimValue
        }
        avatarFile {
          id
          createdOn
          fileSize
          mimeType
          storageType
          fileName
          md5
          url
        }
      }
    }
  }
`;

export function createAuthenticationModule(injector: Injector): AuthenticationModule {
  const _user = signal<User | null>(null);
  let _initialized = false;
  let anonymous = false;
  let _initPromise: Promise<void> | null = null;

  const runInit = () => {
    const pending = module.loadUserData().then(userData => {
      if (_initPromise !== pending) return;
      _user.set(userData ?? null);
      _initialized = true;
    }).catch(err => console.error(err));
    _initPromise = pending;
    return pending;
  };

  const module = {
    init: async (): Promise<void> => {
      const pending = _initPromise ?? runInit();
      await pending;
      // Other modules can start authentication before the OIDC callback finishes.
      if (_initPromise === pending && anonymous && injector.get(OAuthService).hasValidAccessToken()) {
        return runInit();
      }
      return _initPromise ?? undefined;
    },
    reload: () => {
      _initialized = false;
      return runInit();
    },
    user: guardedSignal(_user, () => _initialized),
    async loadUserData(): Promise<User | undefined> {
      const oAuthService = injector.get(OAuthService);
      try {
        await oAuthService.loadDiscoveryDocument();
        anonymous = !oAuthService.hasValidAccessToken();
        if (anonymous) {
          return undefined;
        }
        await oAuthService.loadUserProfile();
        return await firstValueFrom(
          injector
            .get(Apollo)
            .query({
              query: GQL_CURRENT_USER,
              fetchPolicy: "no-cache",
              errorPolicy: "none",
            })
            .pipe(map(res => res.data?.currentUser ?? undefined)),
        );
      } catch (err) {
        console.error(err);
      }
      return undefined;
    },
  };
  return module as AuthenticationModule;
}
