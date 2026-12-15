import type { BlobAttachment } from "./attach-blob";
import type { GeexModule } from "@geexcode/geex-angular";

export interface BlobListVariables {
  filter?: {
    id?: { in: string[] };
    fileName?: { eq?: string; contains?: string };
    md5?: { eq: string };
    fileSize?: { eq: number };
    storageType?: { eq: string };
  };
  skip?: number;
  take?: number;
}
export type BlobPage = {
  items: BlobAttachment[];
  totalCount: number;
  pageInfo: { hasNextPage: boolean; hasPreviousPage: boolean };
};
export type CreateBlobVariables = { request: { file: File; storageType: string; md5?: string | null } };
export type DeleteBlobVariables = { request: { ids: string[]; storageType: string } };

export interface BlobStorageModule extends GeexModule<{
  defaultStorageType: string;
  create(variables: CreateBlobVariables, context?: Record<string, unknown>): Promise<{ createBlobObject: BlobAttachment }>;
  list(variables: BlobListVariables): Promise<{ blobObjects: BlobPage }>;
  delete(variables: DeleteBlobVariables, context?: Record<string, unknown>): Promise<{ deleteBlobObject: boolean }>;
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    blobStorage: BlobStorageModule;
  }
}
