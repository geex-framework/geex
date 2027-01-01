import { Injector, signal } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { OAuthService } from "angular-oauth2-oidc";
import type { User } from "@geexcode/geex-extensions-identity";
import { firstValueFrom } from "rxjs";
import { guardedSignal, SilentApollo } from "@geexcode/geex-angular";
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
  let pendingKind: "init" | "session" | "userCache";

  async function loadUserData(userCacheOnly: boolean): Promise<User | null | undefined> {
    const oAuthService = injector.get(OAuthService);
    if (!userCacheOnly) await oAuthService.loadDiscoveryDocument();
    if (!oAuthService.hasValidAccessToken()) return undefined;
    if (!userCacheOnly) await oAuthService.loadUserProfile();
    const apollo = injector.get(Apollo);
    const reader = userCacheOnly ? injector.get(SilentApollo, null) ?? apollo : apollo;
    const result = await firstValueFrom(reader.query({
      query: GQL_CURRENT_USER,
      fetchPolicy: "no-cache",
      errorPolicy: "none",
      context: { queryDeduplication: false },
    }));
    return result.data?.currentUser ?? null;
  }

  async function init(force = false, { userCacheOnly = false } = {}): Promise<void> {
    const oauth = injector.get(OAuthService);
    const kind = !force ? "init" : userCacheOnly && user() && oauth.hasValidAccessToken() ? "userCache" : "session";
    // A session refresh also loads currentUser. A cache read cannot replace a session refresh.
    if (pending && (!force || pendingKind === "session" || pendingKind === kind)) {
      await pending;
    } else if (force || authenticated !== oauth.hasValidAccessToken()) {
      pendingKind = kind;
      const operation: Promise<void> = loadUserData(kind === "userCache").then(profile => {
        if (pending !== operation) return pending;
        // pims 旧契约：头像字段从 avatarFile.url 映射到 avatar（header-user 等组件按 avatar 取值）。
        if (profile) (profile as User & { avatar?: string | null }).avatar = profile.avatarFile?.url ?? null;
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

  return { init, user: guardedSignal(user, () => initialized), loadUserData };
}
