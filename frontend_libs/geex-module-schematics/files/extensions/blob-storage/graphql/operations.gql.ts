import * as Types from '../../../shared/graphql/schema.gql';

import { TypedDocumentNode as DocumentNode } from '@graphql-typed-document-node/core';
import gql from 'graphql-tag';
export type BlobListItem = { __typename?: 'BlobObject', id: string, fileName?: string | null, fileSize: any, md5?: string | null, mimeType?: string | null, storageType: Types.BlobStorageType, url?: string | null, expireAt?: any | null, createdOn: any };

export type blobObjectsVariables = Types.Exact<{
  filter?: Types.InputMaybe<Types.IBlobObjectFilterInput>;
  skip?: Types.InputMaybe<Types.Scalars['Int']['input']>;
  take?: Types.InputMaybe<Types.Scalars['Int']['input']>;
}>;


export type blobObjectsResult = { __typename?: 'Query', blobObjects?: { __typename?: 'BlobObjectsCollectionSegment', totalCount: number, items?: Array<{ __typename?: 'BlobObject', id: string, fileName?: string | null, fileSize: any, md5?: string | null, mimeType?: string | null, storageType: Types.BlobStorageType, url?: string | null, expireAt?: any | null, createdOn: any } | null> | null, pageInfo: { __typename?: 'CollectionSegmentInfo', hasPreviousPage: boolean, hasNextPage: boolean } } | null };

export type createBlobObjectVariables = Types.Exact<{
  request: Types.CreateBlobObjectRequest;
}>;


export type createBlobObjectResult = { __typename?: 'Mutation', createBlobObject: { __typename?: 'BlobObject', id: string, fileName?: string | null, fileSize: any, md5?: string | null, mimeType?: string | null, storageType: Types.BlobStorageType, url?: string | null, expireAt?: any | null, createdOn: any } };

export type deleteBlobObjectVariables = Types.Exact<{
  request: Types.DeleteBlobObjectRequest;
}>;


export type deleteBlobObjectResult = { __typename?: 'Mutation', deleteBlobObject: boolean };

export const BlobListItem = gql`
    fragment BlobListItem on IBlobObject {
  id
  fileName
  fileSize
  md5
  mimeType
  storageType
  url
  expireAt
  createdOn
}
    ` as unknown as DocumentNode<BlobListItem, unknown>;
export const blobObjects = gql`
    query blobObjects($filter: IBlobObjectFilterInput, $skip: Int = 0, $take: Int = 10) {
  blobObjects(filter: $filter, skip: $skip, take: $take) {
    items {
      ...BlobListItem
    }
    pageInfo {
      hasPreviousPage
      hasNextPage
    }
    totalCount
  }
}
    ${BlobListItem}` as unknown as DocumentNode<blobObjectsResult, blobObjectsVariables>;
export const createBlobObject = gql`
    mutation createBlobObject($request: CreateBlobObjectRequest!) {
  createBlobObject(request: $request) {
    ...BlobListItem
  }
}
    ${BlobListItem}` as unknown as DocumentNode<createBlobObjectResult, createBlobObjectVariables>;
export const deleteBlobObject = gql`
    mutation deleteBlobObject($request: DeleteBlobObjectRequest!) {
  deleteBlobObject(request: $request)
}
    ` as unknown as DocumentNode<deleteBlobObjectResult, deleteBlobObjectVariables>;