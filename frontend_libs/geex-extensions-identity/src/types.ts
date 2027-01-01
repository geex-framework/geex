import type { Signal } from "@angular/core";
import type { GeexModule } from "@geexcode/geex-angular";
export type { UiModule } from "@geexcode/geex-angular";
export type { SettingItem, SettingsModule } from "@geexcode/geex-extensions-settings";
export type { Tenant, ITenant, MultiTenantModule } from "@geexcode/geex-extensions-multi-tenant";
export type { MessagingModule } from "@geexcode/geex-extensions-messaging";

export const OrgTypeEnum: Record<string, string> & {
  Default: "Default";
} = {
  Default: "Default",
};

export type OrgTypeEnum = (typeof OrgTypeEnum)[keyof typeof OrgTypeEnum];

export interface Org {
  id: string;
  tenantCode?: string | null;
  orgType: OrgTypeEnum;
  code: string;
  name: string;
  parentOrgCode: string;
}

export type OrgSummary = Pick<Org, "code" | "name" | "tenantCode">;

export interface UserOrgMembership extends OrgSummary {
  allParentOrgs: OrgSummary[];
}

export interface User {
  /** pims 旧契约：头像地址（由 avatarFile.url 映射）。 */
  avatar?: string | null;
  id: string;
  orgs: UserOrgMembership[];
  isEnable: boolean;
  permissions: string[];
  orgCodes: string[];
  username: string;
  claims: { claimType: string; claimValue: string }[];
  roleIds: string[];
  nickname: string | null;
  phoneNumber: string | null;
  email: string | null;
  createdOn: string;
  avatarFileId: string | null;
  avatarFile: {
    id: string;
    createdOn: string;
    fileSize: number;
    mimeType: string | null;
    storageType: string | null;
    fileName: string | null;
    md5: string | null;
    url: string | null;
  } | null;
  roleNames: string[];
}

export interface IdentityModule extends GeexModule<{
  orgs: Signal<Org[]>;
  userOwnedOrgs: Signal<Org[]>;
  /** Pass the saved row to reuse an already published change. Omit it for notifications, deletion and retry. */
  refreshAfterOrgSave(saved?: Pick<Org, "id" | "code" | "name">): Promise<void>;
}> {}

/** Authentication module dependency shape; kept structural to avoid depending on `@geexcode/geex-extensions-authentication`. */
export interface IdentityAuthenticationDeps {
  init: (force?: boolean, options?: { userCacheOnly?: boolean }) => Promise<unknown>;
  user: Signal<User | null>;
}

export interface IdentityModuleDeps {
  multiTenant: Pick<GeexModule, "init">;
  authentication: IdentityAuthenticationDeps;
}

export type IdentityModuleDepsFactory = () => IdentityModuleDeps;

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    identity: IdentityModule;
  }
}
