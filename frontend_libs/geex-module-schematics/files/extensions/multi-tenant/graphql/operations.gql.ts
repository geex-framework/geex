import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
import { PageInfo } from '../../../shared/graphql/fragments.gql';
export type tenantsVariables = Types.Exact<{
  skip?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  take?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  filter?: Types.InputMaybe<Types.ITenantFilterInput>;
}>;


export type tenantsResult = { __typename?: 'Query', tenants?: { __typename?: 'TenantsCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'Tenant', code: string, name: string, isEnabled: boolean, id: string, createdOn: any }> | null, pageInfo: { __typename?: 'CollectionSegmentInfo', hasPreviousPage: boolean, hasNextPage: boolean } } | null };

export type setTenantAvailabilityVariables = Types.Exact<{
  code: Types.Scalars['String']['input'];
  isEnabled: Types.Scalars['Boolean']['input'];
  version: Types.Scalars['String']['input'];
}>;


export type setTenantAvailabilityResult = { __typename?: 'Mutation', setTenantAvailability: boolean };

export type editTenantVariables = Types.Exact<{
  request: Types.EditTenantRequest;
}>;


export type editTenantResult = { __typename?: 'Mutation', editTenant: { __typename?: 'Tenant', id: string, code: string, name: string } };

export type tenantPermissionOptionsVariables = Types.Exact<{
  code?: Types.InputMaybe<Types.Scalars['String']['input']>;
}>;


export type tenantPermissionOptionsResult = { __typename?: 'Query', tenantPermissionOptions: { __typename?: 'TenantPermissionEditor', tenantName?: string | null, tenantRevision?: string | null, availablePermissions: Array<string>, allowedPermissions: Array<string>, version: string, requiresConfirmation: boolean, roles: Array<{ __typename?: 'TenantBuiltInRole', code: string, name: string, isStatic: boolean, isEnabled: boolean, memberCount: number }> } };

export type tenantImpactVariables = Types.Exact<{
  code: Types.Scalars['String']['input'];
}>;


export type tenantImpactResult = { __typename?: 'Query', tenantImpact: { __typename?: 'TenantImpact', code: string, name: string, version: string, isEnabled: boolean, userCount: number, enabledUserCount: number, orgCount: number, roleCount: number } };

export type createTenantVariables = Types.Exact<{
  request: Types.CreateTenantRequest;
}>;


export type createTenantResult = { __typename?: 'Mutation', createTenant: { __typename?: 'Tenant', code: string, isEnabled: boolean, name: string, id: string } };


export const tenants = gql`
    query tenants($skip: Int, $take: Int, $filter: ITenantFilterInput) {
  tenants(skip: $skip, take: $take, filter: $filter) {
    items {
      code
      name
      isEnabled
      id
      createdOn
    }
    pageInfo {
      ...PageInfo
    }
    totalCount
  }
}
    ${PageInfo}` as unknown as DocumentNode<tenantsResult, tenantsVariables>;
export const setTenantAvailability = gql`
    mutation setTenantAvailability($code: String!, $isEnabled: Boolean!, $version: String!) {
  setTenantAvailability(
    request: {code: $code, isEnabled: $isEnabled, version: $version}
  )
}
    ` as unknown as DocumentNode<setTenantAvailabilityResult, setTenantAvailabilityVariables>;
export const editTenant = gql`
    mutation editTenant($request: EditTenantRequest!) {
  editTenant(request: $request) {
    id
    code
    name
  }
}
    ` as unknown as DocumentNode<editTenantResult, editTenantVariables>;
export const tenantPermissionOptions = gql`
    query tenantPermissionOptions($code: String) {
  tenantPermissionOptions(code: $code) {
    tenantName
    tenantRevision
    availablePermissions
    allowedPermissions
    version
    requiresConfirmation
    roles {
      code
      name
      isStatic
      isEnabled
      memberCount
    }
  }
}
    ` as unknown as DocumentNode<tenantPermissionOptionsResult, tenantPermissionOptionsVariables>;
export const tenantImpact = gql`
    query tenantImpact($code: String!) {
  tenantImpact(code: $code) {
    code
    name
    version
    isEnabled
    userCount
    enabledUserCount
    orgCount
    roleCount
  }
}
    ` as unknown as DocumentNode<tenantImpactResult, tenantImpactVariables>;
export const createTenant = gql`
    mutation createTenant($request: CreateTenantRequest!) {
  createTenant(request: $request) {
    code
    isEnabled
    name
    id
  }
}
    ` as unknown as DocumentNode<createTenantResult, createTenantVariables>;