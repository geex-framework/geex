import type { BlobAttachment } from "./attach-blob";
import type { DocumentNode } from "graphql";
import type { GeexModule, GeexMutationContext } from "@geexcode/geex-angular";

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
  totalCount?: number;
  pageInfo?: { hasNextPage: boolean; hasPreviousPage: boolean };
};
export type CreateBlobVariables = { request: { file: File; storageType: string; md5?: string | null } };
/** pims 旧契约：删除走 DeleteBlobObjectRequest 包装（含引用扫描开关），与后端 deleteBlobObject(request) 一致。 */
export type DeleteBlobVariables = { request: { ids: string[]; checkReferences?: boolean; storageType?: string } };

export interface BlobStorageModule extends GeexModule<{
  defaultStorageType: string;
  create(variables: CreateBlobVariables, context?: GeexMutationContext): Promise<{ createBlobObject: BlobAttachment }>;
  /** pims 旧契约：创建附件的 GQL 文档（业务自定义上传使用）。 */
  createDocument: DocumentNode;
  list(variables: BlobListVariables): Promise<{ blobObjects: BlobPage }>;
  delete(variables: DeleteBlobVariables, context?: Record<string, unknown>): Promise<{ deleteBlobObject: boolean }>;
}> {}

declare module "@geexcode/geex-angular" {
  interface GeexModuleMap {
    blobStorage: BlobStorageModule;
  }
}
