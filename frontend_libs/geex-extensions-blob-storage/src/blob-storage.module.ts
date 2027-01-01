import { Injector } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { firstValueFrom } from "rxjs";
import type { BlobAttachment } from "./attach-blob";
import type { BlobStorageModule, BlobPage, BlobListVariables, CreateBlobVariables, DeleteBlobVariables } from "./blob-storage.types";

const GQL_BLOB_OBJECTS: TypedDocumentNode<{ blobObjects: BlobPage }, BlobListVariables> = gql`
  query blobObjects($filter: IBlobObjectFilterInput, $skip: Int = 0, $take: Int = 10) {
    blobObjects(filter: $filter, skip: $skip, take: $take) {
      items { id fileName fileSize md5 mimeType storageType url expireAt createdOn }
      pageInfo { hasPreviousPage hasNextPage }
      totalCount
    }
  }
`;

const GQL_CREATE_BLOB_OBJECT: TypedDocumentNode<{ createBlobObject: BlobAttachment }, CreateBlobVariables> = gql`
  mutation createBlobObject($request: CreateBlobObjectRequest!) {
    createBlobObject(request: $request) { id fileName fileSize md5 mimeType storageType url expireAt createdOn }
  }
`;

const GQL_DELETE_BLOB_OBJECT: TypedDocumentNode<{ deleteBlobObject: boolean }, DeleteBlobVariables> = gql`
  mutation deleteBlobObject($request: DeleteBlobObjectRequest!) {
    deleteBlobObject(request: $request)
  }
`;

export type BlobStorageModuleConfig = {
  readonly defaultStorageType: string;
};

export function createBlobStorageModule(
  injector: Injector,
  config: BlobStorageModuleConfig,
): BlobStorageModule {
  const apollo = () => injector.get(Apollo);
  return {
    defaultStorageType: config.defaultStorageType,
    createDocument: GQL_CREATE_BLOB_OBJECT,
    create: async (variables, context) => {
      const result = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_CREATE_BLOB_OBJECT, variables, errorPolicy: "none",
          context: { ...context?.forCreate(), useMultipart: true },
        }),
      );
      if (!result.data?.createBlobObject?.id) throw new Error("Blob upload returned no result.");
      return result.data;
    },
    list: async variables => {
      const result = await firstValueFrom(
        apollo().query({ query: GQL_BLOB_OBJECTS, variables, fetchPolicy: "no-cache", errorPolicy: "none" }),
      );
      if (!result.data?.blobObjects?.items) throw new Error("Blob lookup returned no result.");
      return result.data;
    },
    delete: async (variables, context) => {
      const result = await firstValueFrom(
        apollo().mutate({ mutation: GQL_DELETE_BLOB_OBJECT, variables, context, errorPolicy: "none" }),
      );
      if (result.data?.deleteBlobObject !== true) throw new Error("Blob deletion was not confirmed.");
      return result.data;
    },
    init: async () => undefined,
  };
}
