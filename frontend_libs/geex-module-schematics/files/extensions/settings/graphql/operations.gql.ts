import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
import { PageInfo } from '../../../shared/graphql/fragments.gql';
export type editSettingVariables = Types.Exact<{
  request: Types.EditSettingRequest;
}>;


export type editSettingResult = { __typename?: 'Mutation', editSetting: { __typename?: 'Setting', name: Types.SettingDefinition, value?: any | null } };

export type restoreTenantSettingInheritanceVariables = Types.Exact<{
  name: Types.SettingDefinition;
  tenantCode?: Types.InputMaybe<Types.Scalars['String']['input']>;
  revision: Types.Scalars['String']['input'];
}>;


export type restoreTenantSettingInheritanceResult = { __typename?: 'Mutation', restoreTenantSettingInheritance: boolean };

export type settingsVariables = Types.Exact<{
  request: Types.GetSettingsRequest;
  skip?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  take?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  filter?: Types.InputMaybe<Types.ManagedSettingFilterInput>;
  includeDetail: Types.Scalars['Boolean']['input'];
}>;


export type settingsResult = { __typename?: 'Query', settings?: { __typename?: 'SettingsCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'ManagedSetting', id: string, name: Types.SettingDefinition, value?: any | null, valueFormat: Types.SettingValueFormat, isSet: boolean, scope: Types.SettingScopeEnumeration, restoreRevision?: string | null, writeTarget?: { __typename?: 'SettingWriteTarget', scope: Types.SettingScopeEnumeration, scopedKey?: string | null, revision: string } | null } | null> | null, pageInfo: { __typename?: 'CollectionSegmentInfo', hasPreviousPage: boolean, hasNextPage: boolean } } | null };

export type SettingBrief = { __typename?: 'ManagedSetting', id: string, name: Types.SettingDefinition, value?: any | null, valueFormat: Types.SettingValueFormat, isSet: boolean, writeTarget?: { __typename?: 'SettingWriteTarget', scope: Types.SettingScopeEnumeration, scopedKey?: string | null, revision: string } | null };

export type SettingDetail = { __typename?: 'ManagedSetting', scope: Types.SettingScopeEnumeration, restoreRevision?: string | null };

export const SettingBrief = gql`
    fragment SettingBrief on ManagedSetting {
  id
  name
  value
  valueFormat
  isSet
  writeTarget {
    scope
    scopedKey
    revision
  }
}
    ` as unknown as DocumentNode<SettingBrief, unknown>;
export const SettingDetail = gql`
    fragment SettingDetail on ManagedSetting {
  scope
  restoreRevision
}
    ` as unknown as DocumentNode<SettingDetail, unknown>;
export const editSetting = gql`
    mutation editSetting($request: EditSettingRequest!) {
  editSetting(request: $request) {
    name
    value
  }
}
    ` as unknown as DocumentNode<editSettingResult, editSettingVariables>;
export const restoreTenantSettingInheritance = gql`
    mutation restoreTenantSettingInheritance($name: SettingDefinition!, $tenantCode: String, $revision: String!) {
  restoreTenantSettingInheritance(
    name: $name
    tenantCode: $tenantCode
    revision: $revision
  )
}
    ` as unknown as DocumentNode<restoreTenantSettingInheritanceResult, restoreTenantSettingInheritanceVariables>;
export const settings = gql`
    query settings($request: GetSettingsRequest!, $skip: Int, $take: Int, $filter: ManagedSettingFilterInput, $includeDetail: Boolean!) {
  settings(request: $request, skip: $skip, take: $take, filter: $filter) {
    items {
      ...SettingBrief
      ...SettingDetail @include(if: $includeDetail)
    }
    pageInfo {
      ...PageInfo
    }
    totalCount
  }
}
    ${SettingBrief}
${SettingDetail}
${PageInfo}` as unknown as DocumentNode<settingsResult, settingsVariables>;