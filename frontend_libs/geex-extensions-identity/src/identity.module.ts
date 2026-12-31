import { Injector, signal } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { deepCopy } from "@delon/util";
import { guardedSignal, SilentApollo } from "@geexcode/geex-angular";
import { firstValueFrom } from "rxjs";
import { isInOrgBranch } from "./org-hierarchy";
import type { IdentityModule, IdentityModuleDepsFactory, Org, User } from "./types";

type RefreshReason = "init" | "force" | "orgChange";

const GQL_ORGS_CACHE: TypedDocumentNode<{ orgsCache: Org[] }, Record<string, never>> = gql`query orgsCache { orgsCache { id orgType code name parentOrgCode ... on Org { tenantCode } } }`;
type CachedUser = Pick<User, "id" | "username" | "isEnable" | "roleNames" | "roleIds" | "nickname" | "phoneNumber" | "email"> & {
  avatarFile: Pick<NonNullable<User["avatarFile"]>, "url"> | null;
};
const GQL_USERS_CACHE: TypedDocumentNode<{ usersCache: CachedUser[] }, Record<string, never>> = gql`
  query usersCache {
    usersCache {
      id
      username
      nickname
      phoneNumber
      email
      isEnable
      roleNames
      roleIds
      avatarFile {
        url
      }
    }
  }
`;

export function createIdentityModule(injector: Injector, deps: IdentityModuleDepsFactory): IdentityModule {
  const orgs = signal<Org[]>([]);
  const owned = signal<Org[]>([]);
  let initialized = false;
  let current: User | null | undefined;
  let pending: Promise<void> | undefined;
  let revision = 0;

  async function refresh(reason: RefreshReason, version: number): Promise<void> {
    const force = reason !== "init";
    const { multiTenant, authentication } = deps();
    const orgChange = reason === "orgChange";
    await Promise.all([multiTenant.init(), authentication.init(force, { userCacheOnly: orgChange })]);
    if (version !== revision) return pending;
    const user = authentication.user();
    if (!force && current === user) return;

    const apollo = injector.get(Apollo);
    // The organization page owns cache recovery after a confirmed write, including subscription refreshes.
    const reader = orgChange ? injector.get(SilentApollo, null) ?? apollo : apollo;
    // Only the latest request may publish the two caches. Apollo normally writes before the promise resolves.
    const options = { fetchPolicy: "no-cache" as const, errorPolicy: "none" as const, context: { queryDeduplication: false } };
    const tree = user ? await firstValueFrom(reader.query({ query: GQL_ORGS_CACHE, ...options })) : undefined;
    if (version !== revision) return pending;
    const items = tree?.data?.orgsCache ?? [];
    apollo.client.writeQuery({ query: GQL_ORGS_CACHE, data: { orgsCache: items } });
    orgs.set(deepCopy(items));
    owned.set(user ? orgs().filter(org => user.orgs.some(member => isInOrgBranch(member, org))) : []);
    current = user;
    initialized = true;
    if (user) {
      // 用户全量缓存非首屏关键路径（消费者是人员显示组件），后台预热不阻塞 initialized 与首页渲染。
      firstValueFrom(reader.query({ query: GQL_USERS_CACHE, ...options }))
        .then(users => {
          if (version !== revision) return;
          apollo.client.writeQuery({ query: GQL_USERS_CACHE, data: { usersCache: users?.data?.usersCache ?? [] } });
        })
        .catch(error => console.error(error));
    }
  }

  function load(reason: RefreshReason): Promise<void> {
    if (!pending || reason !== "init") {
      const version = ++revision;
      pending = refresh(reason, version).finally(() => {
        if (version === revision) pending = undefined;
      });
    }
    return pending;
  }

  return {
    orgs: guardedSignal(orgs, () => initialized),
    userOwnedOrgs: guardedSignal(owned, () => initialized),
    async refreshAfterOrgSave(saved) {
      if (!saved) return load("orgChange");
      // The commit notification may arrive before the mutation receipt.
      // The tree is published only after both cache queries succeed.
      try {
        if (pending) await pending;
      } catch {
        return load("orgChange");
      }
      if (current && current === deps().authentication.user() &&
          orgs().some(org => org.id === saved.id && org.name === saved.name && org.code === saved.code)) return;
      return load("orgChange");
    },
    init: force => load(force ? "force" : "init"),
  };
}
