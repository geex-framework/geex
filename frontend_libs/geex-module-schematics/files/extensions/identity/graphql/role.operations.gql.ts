import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
import { PageInfo } from '../../../shared/graphql/fragments.gql';
export type roleListsVariables = Types.Exact<{
  skip?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  take?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  filter?: Types.InputMaybe<Types.IRoleFilterInput>;
}>;


export type roleListsResult = { __typename?: 'Query', defaultRoleRevision: string, roles?: { __typename?: 'RolesCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'Role', revision: string, createdOn: any, name: string, code: string, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean } | null> | null, pageInfo: { __typename?: 'CollectionSegmentInfo', hasPreviousPage: boolean, hasNextPage: boolean } } | null };

export type rolesCacheVariables = Types.Exact<{ [key: string]: never; }>;


export type rolesCacheResult = { __typename?: 'Query', rolesCache: Array<{ __typename?: 'Role', id: string, tenantCode?: string | null, name: string }> };

export type roleByIdVariables = Types.Exact<{
  id?: Types.InputMaybe<Types.Scalars['String']['input']>;
}>;


export type roleByIdResult = { __typename?: 'Query', roles?: { __typename?: 'RolesCollectionSegment', items?: Array<{ __typename?: 'Role', permissions: Array<string>, name: string, revision: string, createdOn: any, code: string, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean, users: Array<{ __typename?: 'User', id: string }> } | null> | null } | null };

export type createRoleVariables = Types.Exact<{
  request: Types.CreateRoleRequest;
}>;


export type createRoleResult = { __typename?: 'Mutation', createRole: { __typename?: 'Role', permissions: Array<string>, name: string, revision: string, createdOn: any, code: string, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean, users: Array<{ __typename?: 'User', id: string }> } };

export type updateRoleVariables = Types.Exact<{
  request: Types.UpdateRoleRequest;
}>;


export type updateRoleResult = { __typename?: 'Mutation', updateRole: { __typename?: 'Role', id: string, isEnabled: boolean, name: string } };

export type copyRoleVariables = Types.Exact<{
  request: Types.CopyRoleRequest;
}>;


export type copyRoleResult = { __typename?: 'Mutation', copyRole: { __typename?: 'Role', id: string, code: string, name: string } };

export type userPermissionDetailsVariables = Types.Exact<{
  userId: Types.Scalars['String']['input'];
}>;


export type userPermissionDetailsResult = { __typename?: 'Query', userPermissionDetails: { __typename?: 'UserPermissionReview', permissionRevision: string, items: Array<{ __typename?: 'UserPermissionDetail', permission: string, granted: boolean, direct: boolean, superAdmin: boolean, roles: Array<{ __typename?: 'PermissionRole', id: string, name: string }> }> } };

export type roleAssignablePermissionsVariables = Types.Exact<{
  roleId?: Types.InputMaybe<Types.Scalars['String']['input']>;
}>;


export type roleAssignablePermissionsResult = { __typename?: 'Query', roleAssignablePermissions: Array<string> };

export type RoleGrantImpact = { __typename?: 'RolePermissionChange', permissionRevision?: string | null, before: Array<string>, added: Array<string>, removed: Array<string>, memberCount: number, affectedUsers: Array<{ __typename?: 'PermissionAffectedUser', id: string, username: string, added: Array<string>, removed: Array<string> }> };

export type rolePermissionPreviewVariables = Types.Exact<{
  roleId?: Types.InputMaybe<Types.Scalars['String']['input']>;
  allowedPermissions: Array<Types.AppPermission> | Types.AppPermission;
}>;


export type rolePermissionPreviewResult = { __typename?: 'Query', rolePermissionPreview: { __typename?: 'RolePermissionChange', permissionRevision?: string | null, before: Array<string>, added: Array<string>, removed: Array<string>, memberCount: number, affectedUsers: Array<{ __typename?: 'PermissionAffectedUser', id: string, username: string, added: Array<string>, removed: Array<string> }> } };

export type roleCopyPreviewVariables = Types.Exact<{
  source: Types.RevisionTargetInput;
  toRoleCode: Types.Scalars['String']['input'];
}>;


export type roleCopyPreviewResult = { __typename?: 'Query', roleCopyPreview: { __typename?: 'RoleCopyReview', targetId?: string | null, targetName?: string | null, permissions: { __typename?: 'RolePermissionChange', permissionRevision?: string | null, before: Array<string>, added: Array<string>, removed: Array<string>, memberCount: number, affectedUsers: Array<{ __typename?: 'PermissionAffectedUser', id: string, username: string, added: Array<string>, removed: Array<string> }> } } };

export type authorizeVariables = Types.Exact<{
  request: Types.AuthorizeRequest;
}>;


export type authorizeResult = { __typename?: 'Mutation', authorize: boolean };

export type setRoleDefaultVariables = Types.Exact<{
  roleId: Types.Scalars['String']['input'];
  revision: Types.Scalars['String']['input'];
  defaultRoleRevision: Types.Scalars['String']['input'];
}>;


export type setRoleDefaultResult = { __typename?: 'Mutation', setRoleDefault: boolean };

export type deleteRoleVariables = Types.Exact<{
  targets: Array<Types.RevisionTargetInput> | Types.RevisionTargetInput;
}>;


export type deleteRoleResult = { __typename?: 'Mutation', deleteRole: boolean };

export type RoleBrief = { __typename?: 'Role', revision: string, createdOn: any, name: string, code: string, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean };

export type RoleDetail = { __typename?: 'Role', permissions: Array<string>, name: string, revision: string, createdOn: any, code: string, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean, users: Array<{ __typename?: 'User', id: string }> };

export type RoleMinimal = { __typename?: 'Role', id: string, tenantCode?: string | null, name: string };

export const RoleGrantImpact = gql`
    fragment RoleGrantImpact on RolePermissionChange {
  permissionRevision
  before
  added
  removed
  memberCount
  affectedUsers {
    id
    username
    added
    removed
  }
}
    ` as unknown as DocumentNode<RoleGrantImpact, unknown>;
export const RoleBrief = gql`
    fragment RoleBrief on Role {
  revision
  createdOn
  name
  code
  id
  isStatic
  isDefault
  isEnabled
}
    ` as unknown as DocumentNode<RoleBrief, unknown>;
export const RoleDetail = gql`
    fragment RoleDetail on Role {
  ...RoleBrief
  permissions
  name
  users {
    id
  }
}
    ${RoleBrief}` as unknown as DocumentNode<RoleDetail, unknown>;
export const RoleMinimal = gql`
    fragment RoleMinimal on Role {
  id
  tenantCode
  name
}
    ` as unknown as DocumentNode<RoleMinimal, unknown>;
export const roleLists = gql`
    query roleLists($skip: Int, $take: Int, $filter: IRoleFilterInput) {
  defaultRoleRevision
  roles(skip: $skip, take: $take, filter: $filter) {
    items {
      ...RoleBrief
    }
    pageInfo {
      ...PageInfo
    }
    totalCount
  }
}
    ${RoleBrief}
${PageInfo}` as unknown as DocumentNode<roleListsResult, roleListsVariables>;
export const rolesCache = gql`
    query rolesCache {
  rolesCache {
    ...RoleMinimal
  }
}
    ${RoleMinimal}` as unknown as DocumentNode<rolesCacheResult, rolesCacheVariables>;
export const roleById = gql`
    query roleById($id: String) {
  roles(skip: 0, take: 1, filter: {id: {eq: $id}}) {
    items {
      ...RoleDetail
    }
  }
}
    ${RoleDetail}` as unknown as DocumentNode<roleByIdResult, roleByIdVariables>;
export const createRole = gql`
    mutation createRole($request: CreateRoleRequest!) {
  createRole(request: $request) {
    ...RoleDetail
  }
}
    ${RoleDetail}` as unknown as DocumentNode<createRoleResult, createRoleVariables>;
export const updateRole = gql`
    mutation updateRole($request: UpdateRoleRequest!) {
  updateRole(request: $request) {
    id
    isEnabled
    name
  }
}
    ` as unknown as DocumentNode<updateRoleResult, updateRoleVariables>;
export const copyRole = gql`
    mutation copyRole($request: CopyRoleRequest!) {
  copyRole(request: $request) {
    id
    code
    name
  }
}
    ` as unknown as DocumentNode<copyRoleResult, copyRoleVariables>;
export const userPermissionDetails = gql`
    query userPermissionDetails($userId: String!) {
  userPermissionDetails(userId: $userId) {
    permissionRevision
    items {
      permission
      granted
      direct
      superAdmin
      roles {
        id
        name
      }
    }
  }
}
    ` as unknown as DocumentNode<userPermissionDetailsResult, userPermissionDetailsVariables>;
export const roleAssignablePermissions = gql`
    query roleAssignablePermissions($roleId: String) {
  roleAssignablePermissions(roleId: $roleId)
}
    ` as unknown as DocumentNode<roleAssignablePermissionsResult, roleAssignablePermissionsVariables>;
export const rolePermissionPreview = gql`
    query rolePermissionPreview($roleId: String, $allowedPermissions: [AppPermission!]!) {
  rolePermissionPreview(roleId: $roleId, allowedPermissions: $allowedPermissions) {
    ...RoleGrantImpact
  }
}
    ${RoleGrantImpact}` as unknown as DocumentNode<rolePermissionPreviewResult, rolePermissionPreviewVariables>;
export const roleCopyPreview = gql`
    query roleCopyPreview($source: RevisionTargetInput!, $toRoleCode: String!) {
  roleCopyPreview(source: $source, toRoleCode: $toRoleCode) {
    targetId
    targetName
    permissions {
      ...RoleGrantImpact
    }
  }
}
    ${RoleGrantImpact}` as unknown as DocumentNode<roleCopyPreviewResult, roleCopyPreviewVariables>;
export const authorize = gql`
    mutation authorize($request: AuthorizeRequest!) {
  authorize(request: $request)
}
    ` as unknown as DocumentNode<authorizeResult, authorizeVariables>;
export const setRoleDefault = gql`
    mutation setRoleDefault($roleId: String!, $revision: String!, $defaultRoleRevision: String!) {
  setRoleDefault(
    request: {roleId: $roleId, revision: $revision, defaultRoleRevision: $defaultRoleRevision}
  )
}
    ` as unknown as DocumentNode<setRoleDefaultResult, setRoleDefaultVariables>;
export const deleteRole = gql`
    mutation deleteRole($targets: [RevisionTargetInput!]!) {
  deleteRole(targets: $targets)
}
    ` as unknown as DocumentNode<deleteRoleResult, deleteRoleVariables>;