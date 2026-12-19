import { Injector, signal } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { OAuthService } from "angular-oauth2-oidc";
import type { User } from "@geexcode/geex-extensions-identity";
import { firstValueFrom } from "rxjs";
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
  const user = signal<User | null>(null);
  let initialized = false;
  let authenticated: boolean | undefined;
  let pending: Promise<void> | undefined;
  let refreshing = false;

  async function loadUserData(): Promise<User | null | undefined> {
    const oAuthService = injector.get(OAuthService);
    await oAuthService.loadDiscoveryDocument();
    if (!oAuthService.hasValidAccessToken()) return undefined;
    await oAuthService.loadUserProfile();
    const result = await firstValueFrom(injector.get(Apollo).query({
      query: GQL_CURRENT_USER,
      fetchPolicy: "no-cache",
      errorPolicy: "none",
      context: { queryDeduplication: false },
    }));
    return result.data?.currentUser ?? null;
  }

  async function init(force = false): Promise<void> {
    const oauth = injector.get(OAuthService);
    if (pending && (!force || refreshing)) {
      await pending;
    } else if (force || authenticated !== oauth.hasValidAccessToken()) {
      refreshing = force;
      const operation: Promise<void> = loadUserData().then(profile => {
        if (pending !== operation) return pending;
        user.set(profile ?? null);
        authenticated = profile !== undefined;
        initialized = true;
        return;
      }, error => {
        if (pending !== operation) return pending;
        authenticated = undefined;
        throw error;
      }).finally(() => {
        if (pending === operation) pending = undefined;
      });
      pending = operation;
      await operation;
    }
    // The OIDC callback can complete while another module is awaiting anonymous startup.
    if (authenticated === false && oauth.hasValidAccessToken()) await init(true);
  }

  return { init, user: guardedSignal(user, () => initialized) };
}
