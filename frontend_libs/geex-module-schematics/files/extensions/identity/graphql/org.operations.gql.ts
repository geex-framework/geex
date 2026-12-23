import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
export type orgsVariables = Types.Exact<{
  filter?: Types.InputMaybe<Types.IOrgFilterInput>;
  skip?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  take?: Types.InputMaybe<Types.Scalars['Int']['input']>;
}>;


export type orgsResult = { __typename?: 'Query', orgs?: { __typename?: 'OrgsCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'Org', revision: string, code: string, tenantCode?: string | null, name: string, orgType: Types.OrgTypeEnum, parentOrgCode: string, id: string } | null> | null } | null };

export type createOrgVariables = Types.Exact<{
  request: Types.CreateOrgRequest;
}>;


export type createOrgResult = { __typename?: 'Mutation', createOrg: { __typename?: 'Org', revision: string, code: string, tenantCode?: string | null, name: string, orgType: Types.OrgTypeEnum, parentOrgCode: string, id: string } };

export type orgDeletionScopeVariables = Types.Exact<{
  ids: Array<Types.Scalars['String']['input']> | Types.Scalars['String']['input'];
}>;


export type orgDeletionScopeResult = { __typename?: 'Query', orgDeletionScope: Array<string> };

export type deleteOrgVariables = Types.Exact<{
  targets: Array<Types.RevisionTargetInput> | Types.RevisionTargetInput;
  expectedIds: Array<Types.Scalars['String']['input']> | Types.Scalars['String']['input'];
}>;


export type deleteOrgResult = { __typename?: 'Mutation', deleteOrg: boolean };

export type OrgBrief = { __typename?: 'Org', revision: string, code: string, tenantCode?: string | null, name: string, orgType: Types.OrgTypeEnum, parentOrgCode: string, id: string };

export type updateOrgVariables = Types.Exact<{
  request: Types.UpdateOrgRequest;
}>;


export type updateOrgResult = { __typename?: 'Mutation', updateOrg: { __typename?: 'Org', revision: string, code: string, tenantCode?: string | null, name: string, orgType: Types.OrgTypeEnum, parentOrgCode: string, id: string } };

export type moveOrgVariables = Types.Exact<{
  request: Types.MoveOrgRequest;
}>;


export type moveOrgResult = { __typename?: 'Mutation', moveOrg: boolean };

export type importOrgVariables = Types.Exact<{
  request: Types.ImportOrgRequest;
}>;


export type importOrgResult = { __typename?: 'Mutation', importOrg: Array<{ __typename?: 'Org', revision: string, code: string, tenantCode?: string | null, name: string, orgType: Types.OrgTypeEnum, parentOrgCode: string, id: string }> };

export type fixUserOrgVariables = Types.Exact<{ [key: string]: never; }>;


export type fixUserOrgResult = { __typename?: 'Mutation', fixUserOrg: boolean };

export const OrgBrief = gql`
    fragment OrgBrief on Org {
  revision
  code
  tenantCode
  name
  orgType
  parentOrgCode
  id
}
    ` as unknown as DocumentNode<OrgBrief, unknown>;
export const orgs = gql`
    query orgs($filter: IOrgFilterInput, $skip: Int = 0, $take: Int = 999) {
  orgs(skip: $skip, take: $take, filter: $filter) {
    totalCount
    items {
      ...OrgBrief
    }
  }
}
    ${OrgBrief}` as unknown as DocumentNode<orgsResult, orgsVariables>;
export const createOrg = gql`
    mutation createOrg($request: CreateOrgRequest!) {
  createOrg(request: $request) {
    ...OrgBrief
  }
}
    ${OrgBrief}` as unknown as DocumentNode<createOrgResult, createOrgVariables>;
export const orgDeletionScope = gql`
    query orgDeletionScope($ids: [String!]!) {
  orgDeletionScope(ids: $ids)
}
    ` as unknown as DocumentNode<orgDeletionScopeResult, orgDeletionScopeVariables>;
export const deleteOrg = gql`
    mutation deleteOrg($targets: [RevisionTargetInput!]!, $expectedIds: [String!]!) {
  deleteOrg(targets: $targets, expectedIds: $expectedIds)
}
    ` as unknown as DocumentNode<deleteOrgResult, deleteOrgVariables>;
export const updateOrg = gql`
    mutation updateOrg($request: UpdateOrgRequest!) {
  updateOrg(request: $request) {
    ...OrgBrief
  }
}
    ${OrgBrief}` as unknown as DocumentNode<updateOrgResult, updateOrgVariables>;
export const moveOrg = gql`
    mutation moveOrg($request: MoveOrgRequest!) {
  moveOrg(request: $request)
}
    ` as unknown as DocumentNode<moveOrgResult, moveOrgVariables>;
export const importOrg = gql`
    mutation importOrg($request: ImportOrgRequest!) {
  importOrg(request: $request) {
    ...OrgBrief
  }
}
    ${OrgBrief}` as unknown as DocumentNode<importOrgResult, importOrgVariables>;
export const fixUserOrg = gql`
    mutation fixUserOrg {
  fixUserOrg
}
    ` as unknown as DocumentNode<fixUserOrgResult, fixUserOrgVariables>;