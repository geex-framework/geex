import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
import { PageInfo } from '../../../shared/graphql/fragments.gql';
export type roleListsVariables = Types.Exact<{
  skip?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  take?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  filter?: Types.InputMaybe<Types.IRoleFilterInput>;
}>;


export type roleListsResult = { __typename?: 'Query', roles?: { __typename?: 'RolesCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'Role', createdOn: any, name: string, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean } | null> | null, pageInfo: { __typename?: 'CollectionSegmentInfo', hasPreviousPage: boolean, hasNextPage: boolean } } | null };

export type rolesCacheVariables = Types.Exact<{ [key: string]: never; }>;


export type rolesCacheResult = { __typename?: 'Query', rolesCache: Array<{ __typename?: 'Role', id: string, tenantCode?: string | null, name: string }> };

export type roleByNameVariables = Types.Exact<{
  name?: Types.InputMaybe<Types.Scalars['String']['input']>;
}>;


export type roleByNameResult = { __typename?: 'Query', roles?: { __typename?: 'RolesCollectionSegment', items?: Array<{ __typename?: 'Role', permissions: Array<string>, name: string, createdOn: any, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean, users: Array<{ __typename?: 'User', id: string }> } | null> | null } | null };

export type roleByIdVariables = Types.Exact<{
  id?: Types.InputMaybe<Types.Scalars['String']['input']>;
}>;


export type roleByIdResult = { __typename?: 'Query', roles?: { __typename?: 'RolesCollectionSegment', items?: Array<{ __typename?: 'Role', permissions: Array<string>, name: string, createdOn: any, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean, users: Array<{ __typename?: 'User', id: string }> } | null> | null } | null };

export type createRoleVariables = Types.Exact<{
  request: Types.CreateRoleRequest;
}>;


export type createRoleResult = { __typename?: 'Mutation', createRole: { __typename?: 'Role', permissions: Array<string>, name: string, createdOn: any, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean, users: Array<{ __typename?: 'User', id: string }> } };

export type updateRoleVariables = Types.Exact<{
  request: Types.UpdateRoleRequest;
}>;


export type updateRoleResult = { __typename?: 'Mutation', updateRole: { __typename?: 'Role', id: string, isEnabled: boolean, name: string } };

export type userPermissionDetailsVariables = Types.Exact<{
  userId: Types.Scalars['String']['input'];
}>;


export type userPermissionDetailsResult = { __typename?: 'Query', userPermissionDetails: Array<{ __typename?: 'UserPermissionDetail', permission: string, granted: boolean, direct: boolean, superAdmin: boolean, roles: Array<{ __typename?: 'PermissionRole', id: string, name: string }> }> };

export type roleAssignablePermissionsVariables = Types.Exact<{
  roleId?: Types.InputMaybe<Types.Scalars['String']['input']>;
}>;


export type roleAssignablePermissionsResult = { __typename?: 'Query', roleAssignablePermissions: Array<string> };

export type rolePermissionPreviewVariables = Types.Exact<{
  roleId?: Types.InputMaybe<Types.Scalars['String']['input']>;
  allowedPermissions: Array<Types.AppPermission> | Types.AppPermission;
}>;


export type rolePermissionPreviewResult = { __typename?: 'Query', rolePermissionPreview: { __typename?: 'RolePermissionChange', before: Array<string>, added: Array<string>, removed: Array<string>, memberCount: number, affectedUsers: Array<{ __typename?: 'PermissionAffectedUser', id: string, username: string, added: Array<string>, removed: Array<string> }> } };

export type authorizeVariables = Types.Exact<{
  request: Types.AuthorizeRequest;
}>;


export type authorizeResult = { __typename?: 'Mutation', authorize: boolean };

export type setRoleDefaultVariables = Types.Exact<{
  roleId: Types.Scalars['String']['input'];
}>;


export type setRoleDefaultResult = { __typename?: 'Mutation', setRoleDefault: boolean };

export type deleteRoleVariables = Types.Exact<{
  ids: Array<Types.Scalars['String']['input']> | Types.Scalars['String']['input'];
}>;


export type deleteRoleResult = { __typename?: 'Mutation', deleteRole?: boolean | null };

export type RoleBrief = { __typename?: 'Role', createdOn: any, name: string, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean };

export type RoleDetail = { __typename?: 'Role', permissions: Array<string>, name: string, createdOn: any, id: string, isStatic: boolean, isDefault: boolean, isEnabled: boolean, users: Array<{ __typename?: 'User', id: string }> };

export type RoleMinimal = { __typename?: 'Role', id: string, tenantCode?: string | null, name: string };

export const RoleBrief = gql`
    fragment RoleBrief on Role {
  createdOn
  name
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
export const roleByName = gql`
    query roleByName($name: String) {
  roles(skip: 0, take: 1, filter: {name: {eq: $name}}) {
    items {
      ...RoleDetail
    }
  }
}
    ${RoleDetail}` as unknown as DocumentNode<roleByNameResult, roleByNameVariables>;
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
export const userPermissionDetails = gql`
    query userPermissionDetails($userId: String!) {
  userPermissionDetails(userId: $userId) {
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
    ` as unknown as DocumentNode<userPermissionDetailsResult, userPermissionDetailsVariables>;
export const roleAssignablePermissions = gql`
    query roleAssignablePermissions($roleId: String) {
  roleAssignablePermissions(roleId: $roleId)
}
    ` as unknown as DocumentNode<roleAssignablePermissionsResult, roleAssignablePermissionsVariables>;
export const rolePermissionPreview = gql`
    query rolePermissionPreview($roleId: String, $allowedPermissions: [AppPermission!]!) {
  rolePermissionPreview(roleId: $roleId, allowedPermissions: $allowedPermissions) {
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
}
    ` as unknown as DocumentNode<rolePermissionPreviewResult, rolePermissionPreviewVariables>;
export const authorize = gql`
    mutation authorize($request: AuthorizeRequest!) {
  authorize(request: $request)
}
    ` as unknown as DocumentNode<authorizeResult, authorizeVariables>;
export const setRoleDefault = gql`
    mutation setRoleDefault($roleId: String!) {
  setRoleDefault(request: {roleId: $roleId})
}
    ` as unknown as DocumentNode<setRoleDefaultResult, setRoleDefaultVariables>;
export const deleteRole = gql`
    mutation deleteRole($ids: [String!]!) {
  deleteRole(ids: $ids)
}
    ` as unknown as DocumentNode<deleteRoleResult, deleteRoleVariables>;