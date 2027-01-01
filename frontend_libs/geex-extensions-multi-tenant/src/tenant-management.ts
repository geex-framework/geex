import { gql, type TypedDocumentNode } from "apollo-angular";
import type { Tenant } from "./multi-tenant.types";

// These operations and permission keys are absent from a single-tenant host's generated client.
export const tenantPermissions = {
  query: "multiTenant_query_tenants",
  create: "multiTenant_mutation_createTenant",
  edit: "multiTenant_mutation_editTenant",
} as const;

export type TenantRow = Tenant & { id: string; createdOn: string };
export type TenantPage = {
  items?: TenantRow[] | null;
  totalCount: number;
  pageInfo: { hasPreviousPage: boolean; hasNextPage: boolean };
};
type StringFilter = { eq?: string; contains?: string };
type TenantFilter = { code?: StringFilter; name?: StringFilter; or?: TenantFilter[] };

export const tenants: TypedDocumentNode<
  { tenants?: TenantPage | null }, { skip?: number; take?: number; filter?: TenantFilter }
> = gql`
  query tenants($skip: Int, $take: Int, $filter: ITenantFilterInput) {
    tenants(skip: $skip, take: $take, filter: $filter) {
      items { code name isEnabled id createdOn }
      pageInfo { hasPreviousPage hasNextPage }
      totalCount
    }
  }
`;

export type TenantImpact = Tenant & {
  version: string;
  userCount: number;
  enabledUserCount: number;
  orgCount: number;
  roleCount: number;
};

export const tenantImpact: TypedDocumentNode<{ tenantImpact: TenantImpact }, { code: string }> = gql`
  query tenantImpact($code: String!) {
    tenantImpact(code: $code) { code name version isEnabled userCount enabledUserCount orgCount roleCount }
  }
`;

export const setTenantAvailability: TypedDocumentNode<
  { setTenantAvailability: boolean }, Pick<TenantImpact, "code" | "isEnabled" | "version">
> = gql`
  mutation setTenantAvailability($code: String!, $isEnabled: Boolean!, $version: String!) {
    setTenantAvailability(request: { code: $code, isEnabled: $isEnabled, version: $version })
  }
`;

export interface TenantPermissionOptions {
  tenantName?: string | null;
  tenantRevision?: string | null;
  availablePermissions: string[];
  allowedPermissions: string[];
  version: string;
  requiresConfirmation: boolean;
  roles: { code: string; name: string; isStatic: boolean; isEnabled: boolean; memberCount: number }[];
}

export const tenantPermissionOptions: TypedDocumentNode<
  { tenantPermissionOptions: TenantPermissionOptions }, { code?: string }
> = gql`
  query tenantPermissionOptions($code: String) {
    tenantPermissionOptions(code: $code) {
      tenantName tenantRevision availablePermissions allowedPermissions version requiresConfirmation
      roles { code name isStatic isEnabled memberCount }
    }
  }
`;

type CreateTenantRequest = {
  code: string;
  name: string;
  allowedPermissions?: string[];
  initialization?: { adminUsername: string; password: string };
};

export const createTenant: TypedDocumentNode<{ createTenant: Tenant & { id: string } }, { request: CreateTenantRequest }> = gql`
  mutation createTenant($request: CreateTenantRequest!) {
    createTenant(request: $request) { code isEnabled name id }
  }
`;

type EditTenantRequest = {
  code: string;
  name?: string;
  revision?: string | null;
  permissionLimit?: { version: string; allowedPermissions: string[] };
};

export const editTenant: TypedDocumentNode<
  { editTenant: Pick<TenantRow, "id" | "code" | "name"> }, { request: EditTenantRequest }
> = gql`
  mutation editTenant($request: EditTenantRequest!) {
    editTenant(request: $request) { id code name }
  }
`;
