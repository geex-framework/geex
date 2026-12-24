import { DestroyRef, ErrorHandler, inject, signal } from "@angular/core";
import { deepGet } from "@delon/util/other";
import { geex, GeexMutation } from "@geexcode/geex-angular";
import { firstValueFrom, Observable } from "rxjs";
import type { NzUploadFile } from "ng-zorro-antd/upload";

function isBlobId(value: unknown): value is string {
  return typeof value === "string" && !!value.trim();
}

// NZ-ZORRO matches upload callbacks and removals by uid. Restored rows need their own keys too.
let nextRow = 0;
const restoredUid = () => "geex-upload-" + ++nextRow;

async function confirmRemoval(
  mutation: GeexMutation,
  file: NzUploadFile,
  deleteRemote?: Observable<boolean>,
): Promise<boolean> {
  if (!deleteRemote || (await firstValueFrom(deleteRemote)) !== true) return true;
  const id = file.id;
  if (!isBlobId(id)) return false;
  const result = await mutation.run(
    () => geex.blobStorage.delete({ ids: [id] }),
    data => data.deleteBlobObject === true,
  );
  return !!result;
}

async function fetchFilesByIds(ids: string[]): Promise<NzUploadFile[]> {
  const { blobObjects } = await geex.blobStorage.list({ filter: { id: { in: ids } }, take: ids.length });
  return blobObjects.items.map(item => ({
    name: item.fileName ?? item.id,
    uid: restoredUid(),
    id: item.id,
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

  update(files: NzUploadFile[], paths: UploadPaths = {}): void {
    const retained = new Map<string, NzUploadFile>();
    for (const file of files) {
      if (file.status !== "done") continue;
      if (file.response != null) {
        const id = deepGet(file.response, paths.idReName ?? "id");
        const url = deepGet(file.response, paths.urlReName ?? "url");
        if (isBlobId(id)) file.id = id;
        if (!file.url && typeof url === "string") file.url = url;
      }
      // A request that finishes later must not replace an already displayed attachment.
      if (isBlobId(file.id) && (!retained.has(file.id) || this.statuses.get(file) === "done")) {
        retained.set(file.id, file);
      }
    }
    const rows = files.filter(file => file.status !== "done" || !isBlobId(file.id) || retained.get(file.id) === file);
    for (const file of rows) this.statuses.set(file, file.status);
    this.current.set(rows);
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
      this.update([]);
      return;
    }
    if (!byId) {
      const models = Array.isArray(value) ? value : [value];
      this.update(models.map(model => restoreUpload(model, paths)), paths);
      return;
    }

    const ids = [...new Set((Array.isArray(value) ? value : [value]).filter(isBlobId))];
    // A new single selection replaces the old file. Multiple selections append to the IDs already in the form.
    this.update(multiple ? ids.map(id => ({ uid: restoredUid(), id, name: id, status: "done" })) : []);
    const initial = this.list;
    if (!ids.length) return;

    const active = () => !this.destroyRef.destroyed && revision === this.revision && (multiple || this.list === initial);
    void fetchFilesByIds(ids).then(files => {
      if (!active()) return;
      if (!multiple) {
        this.update(files);
        return;
      }
      const metadata = new Map(files.map(file => [file.id, file]));
      const placeholders = new Set(initial);
      this.update(this.list.map(file => {
        const details = placeholders.has(file) && metadata.get(file.id);
        return details ? { ...details, uid: file.uid } : file;
      }), paths);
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
  if (model?.uid && model.status && model.response != null) return { ...model, uid: restoredUid() };
  // The stored value already represents the selected response subtree.
  const path = paths.resReName;
  const keys = Array.isArray(path) ? path : path?.split(".").filter(Boolean) ?? [];
  const response = keys.reduceRight((value, key) => ({ [key]: value }), model);
  const id = deepGet(response, paths.idReName ?? "id");
  const url = deepGet(response, paths.urlReName ?? "url") ?? deepGet(model, paths.urlReName ?? "url") ?? model?.url;
  const name = model?.fileName ?? model?.name ?? id ?? url ?? (typeof model === "string" ? model : "");
  return { uid: restoredUid(), name, url, size: model?.fileSize ?? model?.size, status: "done", response };
}

export function uploadValues(files: NzUploadFile[], byId: boolean, paths: UploadPaths): any[] {
  const completed = files.filter(file => file.status === "done");
  if (byId) return completed.map(file => file.id).filter(isBlobId);
  return completed.map(file => paths.resReName ? deepGet(file.response, paths.resReName, file.response) : file.response);
}
