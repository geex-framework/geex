import { DestroyRef, ErrorHandler, inject, signal } from "@angular/core";
import { deepGet } from "@delon/util/other";
import { geex, GeexMutation } from "@geexcode/geex-angular";
import { firstValueFrom, Observable } from "rxjs";
import type { NzUploadFile } from "ng-zorro-antd/upload";

async function confirmRemoval(
  mutation: GeexMutation,
  file: NzUploadFile,
  deleteRemote?: Observable<boolean>,
): Promise<boolean> {
  if (!deleteRemote || (await firstValueFrom(deleteRemote)) !== true) return true;
  if (!file.uid) return false;
  const result = await mutation.run(
    () => geex.blobStorage.delete({ ids: [file.uid] }),
    data => data.deleteBlobObject === true,
  );
  return !!result;
}

async function fetchFilesByIds(ids: string[]): Promise<NzUploadFile[]> {
  const { blobObjects } = await geex.blobStorage.list({ filter: { id: { in: ids } }, take: ids.length });
  return blobObjects.items.map(item => ({
    name: item.fileName ?? item.id,
    uid: item.id,
    size: item.fileSize,
    url: item.url ?? undefined,
    status: "done",
    linkProps: item.url ? { download: item.url } : undefined,
  }));
}

export class UploadFiles {
  private readonly current = signal<NzUploadFile[]>([]);
  private readonly statuses = new WeakMap<NzUploadFile, NzUploadFile["status"]>();
  private readonly removal = new GeexMutation();
  private readonly destroyRef = inject(DestroyRef);
  private readonly errors = inject(ErrorHandler);
  private revision = 0;

  get list(): NzUploadFile[] {
    return this.current();
  }

  set list(files: NzUploadFile[]) {
    for (const file of files) this.statuses.set(file, file.status);
    this.current.set(files);
  }

  async canRemove(
    file: NzUploadFile,
    remove?: (file: NzUploadFile) => boolean | Observable<boolean>,
    deleteRemote?: Observable<boolean>,
  ): Promise<boolean> {
    // NZ-ZORRO marks the shared file as removed before asking for approval.
    if (file.status === "removed") file.status = this.statuses.get(file);
    const revision = this.revision;
    try {
      const decision = remove ? remove(file) : await confirmRemoval(this.removal, file, deleteRemote);
      const allowed = typeof decision === "boolean" ? decision : await firstValueFrom(decision, { defaultValue: false });
      return allowed && !this.destroyRef.destroyed && revision === this.revision;
    } catch (error) {
      this.errors.handleError(error);
      return false;
    }
  }

  reset(value: unknown, byId: boolean, multiple: boolean, paths: UploadPaths = {}): void {
    const revision = ++this.revision;
    if (value == null || value === "") {
      this.list = [];
      return;
    }
    if (!byId) {
      const models = Array.isArray(value) ? value : [value];
      this.list = models.map(model => restoreUpload(model, paths));
      return;
    }

    const ids = typeof value === "string" ? [value] : value as string[];
    // A new single selection replaces the old file. Multiple selections append to the IDs already in the form.
    const initial: NzUploadFile[] = multiple ? ids.map(uid => ({ uid, name: uid, status: "done" })) : [];
    this.list = initial;
    if (!ids.length) return;

    const active = () => !this.destroyRef.destroyed && revision === this.revision && (multiple || this.list === initial);
    void fetchFilesByIds(ids).then(files => {
      if (!active()) return;
      if (!multiple) {
        this.list = files;
        return;
      }
      const byId = new Map(files.map(file => [file.uid, file]));
      this.list = this.list.map(file => initial.includes(file) ? byId.get(file.uid) ?? file : file);
    }, error => {
      if (active()) this.errors.handleError(error);
    });
  }
}

type UploadPaths = {
  idReName?: string;
  urlReName?: string;
  resReName?: string | string[];
};

function restoreUpload(model: any, paths: UploadPaths): NzUploadFile {
  if (model?.uid && model.status && model.response != null) return model;
  // The stored value already represents the selected response subtree.
  const path = paths.resReName;
  const keys = Array.isArray(path) ? path : path?.split(".").filter(Boolean) ?? [];
  const response = keys.reduceRight((value, key) => ({ [key]: value }), model);
  const id = deepGet(response, paths.idReName ?? "id") ?? deepGet(model, paths.idReName ?? "id")
    ?? model?.id ?? model?.uid ?? (typeof model === "string" ? model : undefined);
  const url = deepGet(response, paths.urlReName ?? "url") ?? deepGet(model, paths.urlReName ?? "url") ?? model?.url;
  const name = model?.fileName ?? model?.name ?? id ?? url;
  return { uid: id, name, url, size: model?.fileSize ?? model?.size, status: "done", response };
}

export function uploadValues(files: NzUploadFile[], byId: boolean, paths: UploadPaths): any[] {
  return completedUploads(files, paths.idReName ?? "id", paths.urlReName).map(file => {
    if (byId) return file.uid;
    return paths.resReName ? deepGet(file.response, paths.resReName, file.response) : file.response;
  });
}

export function completedUploads(files: NzUploadFile[], idPath: string, urlPath?: string): NzUploadFile[] {
  const completed = files.filter(file => file.status === "done");
  for (const file of completed) {
    if (!file.response) continue;
    const url = deepGet(file.response, urlPath);
    const id = deepGet(file.response, idPath);
    if (!file.url && typeof url === "string" && url) file.url = url;
    if (typeof id === "string" && id) file.id = file.uid = id;
  }
  return completed;
}
