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
}>;


export type setTenantAvailabilityResult = { __typename?: 'Mutation', setTenantAvailability: boolean };

export type editTenantVariables = Types.Exact<{
  code: Types.Scalars['String']['input'];
  name: Types.Scalars['String']['input'];
}>;


export type editTenantResult = { __typename?: 'Mutation', editTenant: { __typename?: 'Tenant', id: string, code: string, name: string } };

export type tenantAssignablePermissionsVariables = Types.Exact<{ [key: string]: never; }>;


export type tenantAssignablePermissionsResult = { __typename?: 'Query', myPermissions: Array<string> };

export type tenantImpactVariables = Types.Exact<{
  code: Types.Scalars['String']['input'];
}>;


export type tenantImpactResult = { __typename?: 'Query', tenantImpact: { __typename?: 'TenantImpact', isEnabled: boolean, userCount: number, enabledUserCount: number, orgCount: number, roleCount: number } };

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
    mutation setTenantAvailability($code: String!, $isEnabled: Boolean!) {
  setTenantAvailability(request: {code: $code, isEnabled: $isEnabled})
}
    ` as unknown as DocumentNode<setTenantAvailabilityResult, setTenantAvailabilityVariables>;
export const editTenant = gql`
    mutation editTenant($code: String!, $name: String!) {
  editTenant(request: {code: $code, name: $name}) {
    id
    code
    name
  }
}
    ` as unknown as DocumentNode<editTenantResult, editTenantVariables>;
export const tenantAssignablePermissions = gql`
    query tenantAssignablePermissions {
  myPermissions
}
    ` as unknown as DocumentNode<tenantAssignablePermissionsResult, tenantAssignablePermissionsVariables>;
export const tenantImpact = gql`
    query tenantImpact($code: String!) {
  tenantImpact(code: $code) {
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