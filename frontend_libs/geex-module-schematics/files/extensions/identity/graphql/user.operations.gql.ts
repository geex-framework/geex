import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
import { BlobObjectBrief, PageInfo } from '../../../shared/graphql/fragments.gql';
export type userListsVariables = Types.Exact<{
  skip?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  take?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  filter?: Types.InputMaybe<Types.IUserFilterInput>;
  sort?: Types.InputMaybe<Array<Types.IUserSortInput> | Types.IUserSortInput>;
}>;


export type userListsResult = { __typename?: 'Query', users?: { __typename?: 'UsersCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'User', tenantCode?: string | null, deactivationDate?: string | null, createdOn: any, orgCodes: Array<string>, id: string, username: string, nickname?: string | null, phoneNumber?: string | null, email?: string | null, isEnable: boolean, roleNames: Array<string>, roleIds: Array<string> } | null> | null, pageInfo: { __typename?: 'CollectionSegmentInfo', hasPreviousPage: boolean, hasNextPage: boolean } } | null };

export type userByIdVariables = Types.Exact<{
  id?: Types.InputMaybe<Types.Scalars['String']['input']>;
}>;


export type userByIdResult = { __typename?: 'Query', users?: { __typename?: 'UsersCollectionSegment', items?: Array<{ __typename?: 'User', tenantCode?: string | null, deactivationDate?: string | null, permissions: Array<string>, orgCodes: Array<string>, avatarFileId?: string | null, id: string, username: string, nickname?: string | null, phoneNumber?: string | null, email?: string | null, isEnable: boolean, roleNames: Array<string>, roleIds: Array<string>, avatarFile?: { __typename?: 'BlobObject', url?: string | null, id: string, createdOn: any, fileSize: any, mimeType?: string | null, storageType: Types.BlobStorageType, fileName?: string | null, md5?: string | null } | null, orgs: Array<{ __typename?: 'Org', id: string, name: string, code: string, allParentOrgs: Array<{ __typename?: 'Org', code: string, name: string }> }>, claims: Array<{ __typename?: 'UserClaim', claimType: string, claimValue: string }> } | null> | null } | null };

export type usersCacheVariables = Types.Exact<{ [key: string]: never; }>;


export type usersCacheResult = { __typename?: 'Query', usersCache: Array<{ __typename?: 'User', id: string, isEnable: boolean, orgCodes: Array<string>, username: string, nickname?: string | null }> };

export type editUserVariables = Types.Exact<{
  request: Types.EditUserRequest;
}>;


export type editUserResult = { __typename?: 'Mutation', editUser: { __typename?: 'User', id: string } };

export type createUserVariables = Types.Exact<{
  request: Types.CreateUserRequest;
}>;


export type createUserResult = { __typename?: 'Mutation', createUser: { __typename?: 'User', id: string } };

export type resetUserPasswordVariables = Types.Exact<{
  request: Types.ResetUserPasswordRequest;
}>;


export type resetUserPasswordResult = { __typename?: 'Mutation', resetUserPassword: { __typename?: 'User', id: string } };

export type changePasswordVariables = Types.Exact<{
  request: Types.ChangePasswordRequest;
}>;


export type changePasswordResult = { __typename?: 'Mutation', changePassword: boolean };

export type deleteUserVariables = Types.Exact<{
  ids: Array<Types.Scalars['String']['input']> | Types.Scalars['String']['input'];
}>;


export type deleteUserResult = { __typename?: 'Mutation', deleteUser?: boolean | null };

export type UserBrief = { __typename?: 'User', id: string, username: string, nickname?: string | null, phoneNumber?: string | null, email?: string | null, isEnable: boolean, roleNames: Array<string>, roleIds: Array<string> };

export type UserList = { __typename?: 'User', tenantCode?: string | null, deactivationDate?: string | null, createdOn: any, orgCodes: Array<string>, id: string, username: string, nickname?: string | null, phoneNumber?: string | null, email?: string | null, isEnable: boolean, roleNames: Array<string>, roleIds: Array<string> };

export type UserMinimal = { __typename?: 'User', id: string, isEnable: boolean, orgCodes: Array<string>, username: string, nickname?: string | null };

export type UserDetail = { __typename?: 'User', tenantCode?: string | null, deactivationDate?: string | null, permissions: Array<string>, orgCodes: Array<string>, avatarFileId?: string | null, id: string, username: string, nickname?: string | null, phoneNumber?: string | null, email?: string | null, isEnable: boolean, roleNames: Array<string>, roleIds: Array<string>, avatarFile?: { __typename?: 'BlobObject', url?: string | null, id: string, createdOn: any, fileSize: any, mimeType?: string | null, storageType: Types.BlobStorageType, fileName?: string | null, md5?: string | null } | null, orgs: Array<{ __typename?: 'Org', id: string, name: string, code: string, allParentOrgs: Array<{ __typename?: 'Org', code: string, name: string }> }>, claims: Array<{ __typename?: 'UserClaim', claimType: string, claimValue: string }> };

export type changeOrganizationMembersVariables = Types.Exact<{
  request: Types.ChangeOrganizationMembersRequest;
}>;


export type changeOrganizationMembersResult = { __typename?: 'Mutation', changeOrganizationMembers: boolean };

export type previewUserImportVariables = Types.Exact<{
  request: Types.PreviewUserImportRequest;
}>;


export type previewUserImportResult = { __typename?: 'Query', previewUserImport: { __typename?: 'UserImportPreview', errors: Array<{ __typename?: 'UserImportError', rowNumber: number, message: string }>, references?: { __typename?: 'UserImportReferences', organizations: Array<{ __typename?: 'OrganizationReference', id: string, code: string }>, roles: Array<{ __typename?: 'RoleReference', id: string, code: string }> } | null } };

export type importUsersVariables = Types.Exact<{
  request: Types.ImportUsersRequest;
}>;


export type importUsersResult = { __typename?: 'Mutation', importUsers: { __typename?: 'UserImportResult', createdCount: number, errors: Array<{ __typename?: 'UserImportError', rowNumber: number, message: string }> } };

export type previewOrganizationMemberTransferVariables = Types.Exact<{
  request: Types.TransferOrganizationMembersRequest;
}>;


export type previewOrganizationMemberTransferResult = { __typename?: 'Query', previewOrganizationMemberTransfer: Array<{ __typename?: 'OrganizationMemberTransfer', userId: string, username: string, before: Array<string>, after: Array<string> }> };

export type transferOrganizationMembersVariables = Types.Exact<{
  request: Types.TransferOrganizationMembersRequest;
}>;


export type transferOrganizationMembersResult = { __typename?: 'Mutation', transferOrganizationMembers: boolean };

export type userHandoverItemsVariables = Types.Exact<{
  userId: Types.Scalars['String']['input'];
}>;


export type userHandoverItemsResult = { __typename?: 'Query', userHandoverItems: Array<{ __typename?: 'UserHandoverItem', label: string, count: number }> };

export type userChangeRecordsVariables = Types.Exact<{
  userId: Types.Scalars['String']['input'];
  skip: Types.Scalars['Int']['input'];
  take: Types.Scalars['Int']['input'];
}>;


export type userChangeRecordsResult = { __typename?: 'Query', userChangeRecords?: { __typename?: 'UserChangeRecordsCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'UserChangeRecord', id: string, occurredAt: any, actorName: string, source: string, changes: Array<{ __typename?: 'UserChangeValue', key: string, label: string, before: Array<string>, after: Array<string> }> } | null> | null } | null };

export const UserBrief = gql`
    fragment UserBrief on User {
  id
  username
  nickname
  phoneNumber
  email
  isEnable
  roleNames
  roleIds
}
    ` as unknown as DocumentNode<UserBrief, unknown>;
export const UserList = gql`
    fragment UserList on User {
  ...UserBrief
  tenantCode
  deactivationDate
  createdOn
  orgCodes
}
    ${UserBrief}` as unknown as DocumentNode<UserList, unknown>;
export const UserMinimal = gql`
    fragment UserMinimal on User {
  id
  isEnable
  orgCodes
  username
  nickname
}
    ` as unknown as DocumentNode<UserMinimal, unknown>;
export const UserDetail = gql`
    fragment UserDetail on User {
  ...UserBrief
  tenantCode
  deactivationDate
  permissions
  avatarFile {
    url
  }
  orgs {
    id
    allParentOrgs {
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
  orgCodes
  avatarFileId
  avatarFile {
    ...BlobObjectBrief
  }
}
    ${UserBrief}
${BlobObjectBrief}` as unknown as DocumentNode<UserDetail, unknown>;
export const userLists = gql`
    query userLists($skip: Int, $take: Int, $filter: IUserFilterInput, $sort: [IUserSortInput!]) {
  users(skip: $skip, take: $take, filter: $filter, sort: $sort) {
    items {
      ...UserList
    }
    pageInfo {
      ...PageInfo
    }
    totalCount
  }
}
    ${UserList}
${PageInfo}` as unknown as DocumentNode<userListsResult, userListsVariables>;
export const userById = gql`
    query userById($id: String) {
  users(skip: 0, take: 1, filter: {id: {eq: $id}}) {
    items {
      ...UserDetail
    }
  }
}
    ${UserDetail}` as unknown as DocumentNode<userByIdResult, userByIdVariables>;
export const usersCache = gql`
    query usersCache {
  usersCache {
    ...UserMinimal
  }
}
    ${UserMinimal}` as unknown as DocumentNode<usersCacheResult, usersCacheVariables>;
export const editUser = gql`
    mutation editUser($request: EditUserRequest!) {
  editUser(request: $request) {
    id
  }
}
    ` as unknown as DocumentNode<editUserResult, editUserVariables>;
export const createUser = gql`
    mutation createUser($request: CreateUserRequest!) {
  createUser(request: $request) {
    id
  }
}
    ` as unknown as DocumentNode<createUserResult, createUserVariables>;
export const resetUserPassword = gql`
    mutation resetUserPassword($request: ResetUserPasswordRequest!) {
  resetUserPassword(request: $request) {
    id
  }
}
    ` as unknown as DocumentNode<resetUserPasswordResult, resetUserPasswordVariables>;
export const changePassword = gql`
    mutation changePassword($request: ChangePasswordRequest!) {
  changePassword(request: $request)
}
    ` as unknown as DocumentNode<changePasswordResult, changePasswordVariables>;
export const deleteUser = gql`
    mutation deleteUser($ids: [String!]!) {
  deleteUser(ids: $ids)
}
    ` as unknown as DocumentNode<deleteUserResult, deleteUserVariables>;
export const changeOrganizationMembers = gql`
    mutation changeOrganizationMembers($request: ChangeOrganizationMembersRequest!) {
  changeOrganizationMembers(request: $request)
}
    ` as unknown as DocumentNode<changeOrganizationMembersResult, changeOrganizationMembersVariables>;
export const previewUserImport = gql`
    query previewUserImport($request: PreviewUserImportRequest!) {
  previewUserImport(request: $request) {
    errors {
      rowNumber
      message
    }
    references {
      organizations {
        id
        code
      }
      roles {
        id
        code
      }
    }
  }
}
    ` as unknown as DocumentNode<previewUserImportResult, previewUserImportVariables>;
export const importUsers = gql`
    mutation importUsers($request: ImportUsersRequest!) {
  importUsers(request: $request) {
    createdCount
    errors {
      rowNumber
      message
    }
  }
}
    ` as unknown as DocumentNode<importUsersResult, importUsersVariables>;
export const previewOrganizationMemberTransfer = gql`
    query previewOrganizationMemberTransfer($request: TransferOrganizationMembersRequest!) {
  previewOrganizationMemberTransfer(request: $request) {
    userId
    username
    before
    after
  }
}
    ` as unknown as DocumentNode<previewOrganizationMemberTransferResult, previewOrganizationMemberTransferVariables>;
export const transferOrganizationMembers = gql`
    mutation transferOrganizationMembers($request: TransferOrganizationMembersRequest!) {
  transferOrganizationMembers(request: $request)
}
    ` as unknown as DocumentNode<transferOrganizationMembersResult, transferOrganizationMembersVariables>;
export const userHandoverItems = gql`
    query userHandoverItems($userId: String!) {
  userHandoverItems(userId: $userId) {
    label
    count
  }
}
    ` as unknown as DocumentNode<userHandoverItemsResult, userHandoverItemsVariables>;
export const userChangeRecords = gql`
    query userChangeRecords($userId: String!, $skip: Int!, $take: Int!) {
  userChangeRecords(userId: $userId, skip: $skip, take: $take) {
    totalCount
    items {
      id
      occurredAt
      actorName
      source
      changes {
        key
        label
        before
        after
      }
    }
  }
}
    ` as unknown as DocumentNode<userChangeRecordsResult, userChangeRecordsVariables>;