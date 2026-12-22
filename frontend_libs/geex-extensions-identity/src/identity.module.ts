import { Injector, signal } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { deepCopy } from "@delon/util";
import { guardedSignal } from "@geexcode/geex-angular";
import { firstValueFrom } from "rxjs";
import { isInOrgBranch } from "./org-hierarchy";
import type { IdentityModule, IdentityModuleDepsFactory, Org, User } from "./types";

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

  async function refresh(force: boolean, version: number): Promise<void> {
    const { multiTenant, authentication } = deps();
    await Promise.all([multiTenant.init(), authentication.init(force)]);
    if (version !== revision) return pending;
    const user = authentication.user();
    if (!force && current === user) return;

    const apollo = injector.get(Apollo);
    // Only the latest request may publish the two caches. Apollo normally writes before the promise resolves.
    const options = { fetchPolicy: "no-cache" as const, errorPolicy: "none" as const, context: { queryDeduplication: false } };
    const [tree, users] = user ? await Promise.all([
      firstValueFrom(apollo.query({ query: GQL_ORGS_CACHE, ...options })),
      firstValueFrom(apollo.query({ query: GQL_USERS_CACHE, ...options })),
    ]) : [];
    if (version !== revision) return pending;
    const items = tree?.data?.orgsCache ?? [];
    apollo.client.writeQuery({ query: GQL_ORGS_CACHE, data: { orgsCache: items } });
    apollo.client.writeQuery({ query: GQL_USERS_CACHE, data: { usersCache: users?.data?.usersCache ?? [] } });
    orgs.set(deepCopy(items));
    owned.set(user ? orgs().filter(org => user.orgs.some(member => isInOrgBranch(member, org))) : []);
    current = user;
    initialized = true;
  }

  function init(force = false): Promise<void> {
    if (!pending || force) {
      const version = ++revision;
      pending = refresh(force, version).finally(() => {
        if (version === revision) pending = undefined;
      });
    }
    return pending;
  }

  return {
    orgs: guardedSignal(orgs, () => initialized),
    userOwnedOrgs: guardedSignal(owned, () => initialized),
    async refreshAfterOrgSave(saved) {
      // The commit notification may arrive before the mutation receipt.
      // The tree is published only after both cache queries succeed.
      try {
        if (pending) await pending;
      } catch {
        return init(true);
      }
      if (current && current === deps().authentication.user() &&
          orgs().some(org => org.id === saved.id && org.name === saved.name && org.code === saved.code)) return;
      await init(true);
    },
    init,
  };
}
