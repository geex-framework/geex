import { Injector } from "@angular/core";
import { Apollo, gql, type TypedDocumentNode } from "apollo-angular";
import { firstValueFrom } from "rxjs";
import type { BackupsList, BackupsModule, BackupsVariables } from "./backups.types";

export const BACKUPS_CHANGED: TypedDocumentNode<{ onBackupsChanged: string }, Record<string, never>> = gql`subscription onBackupsChanged { onBackupsChanged }`;

export const BACKUPS: TypedDocumentNode<BackupsList, BackupsVariables> = gql`
  query backups($filter: BackupFilterInput, $skip: Int = 0, $take: Int = 10) {
    backupsEnabled
    backups(filter: $filter, skip: $skip, take: $take) {
      items {
        id databaseName scheduledAt startedAt finishedAt status source errorMessage blobObjectId
        file { id fileName fileSize url }
      }
      totalCount
    }
  }
`;
export const START_BACKUP: TypedDocumentNode<{ startBackup: boolean }, { force: boolean }> = gql`
  mutation startBackup($force: Boolean! = false) { startBackup(force: $force) }
`;
export const START_BACKUP_TRACKED: TypedDocumentNode<{ startBackupTracked: string | null }, { force: boolean }> = gql`
  mutation startBackupTracked($force: Boolean! = false) { startBackupTracked(force: $force) }
`;
export const EXPIRE_BACKUP: TypedDocumentNode<{ expireBackup: boolean }, { id: string }> = gql`
  mutation expireBackup($id: String!) { expireBackup(id: $id) }
`;

export function createBackupsModule(injector: Injector): BackupsModule {
  const apollo = () => injector.get(Apollo);
  return {
    watch: (changed, failed) => apollo().use("subscription").subscribe({
      query: BACKUPS_CHANGED, fetchPolicy: "no-cache", errorPolicy: "none",
    }).subscribe({ next: result => { if (result.data?.onBackupsChanged != null) changed(); }, error: failed }),
    listDocument: BACKUPS,
    startDocument: START_BACKUP,
    startTrackedDocument: START_BACKUP_TRACKED,
    expireDocument: EXPIRE_BACKUP,
    list: async variables => {
      const result = await firstValueFrom(apollo().query({ query: BACKUPS, variables, fetchPolicy: "no-cache", errorPolicy: "none" }));
      if (typeof result.data?.backupsEnabled !== "boolean" ||
          !Array.isArray(result.data.backups?.items) ||
          !Number.isInteger(result.data.backups?.totalCount) || result.data.backups!.totalCount < 0)
        throw new Error("Incomplete database backup data returned.");
      return result.data;
    },
    start: async (force = false) => {
      const result = await firstValueFrom(apollo().mutate({ mutation: START_BACKUP, variables: { force }, errorPolicy: "none" }));
      if (typeof result.data?.startBackup !== "boolean") throw new Error("Missing backup start result.");
      return result.data.startBackup;
    },
    startTracked: async (force = false) => {
      const result = await firstValueFrom(apollo().mutate({ mutation: START_BACKUP_TRACKED, variables: { force }, errorPolicy: "none" }));
      const id = result.data?.startBackupTracked;
      if (id !== null && (typeof id !== "string" || !id.trim())) throw new Error("Missing backup tracking result.");
      return id;
    },
    expire: async id => {
      const result = await firstValueFrom(apollo().mutate({ mutation: EXPIRE_BACKUP, variables: { id }, errorPolicy: "none" }));
      if (typeof result.data?.expireBackup !== "boolean") throw new Error("Missing backup expiration result.");
      return result.data.expireBackup;
    },
    init: async () => undefined,
  };
}
