import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
export type createMockWechatProfileVariables = Types.Exact<{
  request: Types.CreateMockWechatProfileRequest;
}>;


export type createMockWechatProfileResult = { __typename?: 'Mutation', createMockWechatProfile: { __typename?: 'MockWechatProfile', id: string, openId: string, nickname: string, unionId?: string | null, avatar?: string | null, enabled: boolean } };


export const createMockWechatProfile = gql`
    mutation createMockWechatProfile($request: CreateMockWechatProfileRequest!) {
  createMockWechatProfile(request: $request) {
    id
    openId
    nickname
    unionId
    avatar
    enabled
  }
}
    ` as unknown as DocumentNode<createMockWechatProfileResult, createMockWechatProfileVariables>;