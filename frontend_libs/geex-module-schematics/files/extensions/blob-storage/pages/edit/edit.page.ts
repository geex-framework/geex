import { EditPageLayoutComponent, GEEX_I18N, GeexMutation, GeexEditDraft, GeexTabService } from "@geexcode/geex-angular";
import { Component, inject } from "@angular/core";
import { FormControl, FormGroup, Validators } from "@angular/forms";
import { NzMessageService } from "ng-zorro-antd/message";
import { BlobStorageType } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-blob-storage-edit",
  standalone: true,
  imports: [SharedModule, EditPageLayoutComponent],
  templateUrl: "./edit.page.html",
})
export class BlobStorageEditPage {
  private readonly I18N = inject(GEEX_I18N);
  get labels() { return this.I18N.BlobStorage; }
  readonly mutation = new GeexMutation();
  private readonly message = inject(NzMessageService);
  readonly tabs = inject(GeexTabService);
  readonly storageTypes = Object.values(BlobStorageType);
  readonly form = new FormGroup({
    file: new FormControl<File | null>(null, Validators.required),
    storageType: new FormControl<BlobStorageType>(BlobStorageType.FileSystem, { nonNullable: true }),
  });

  readonly draft = new GeexEditDraft<ReturnType<typeof this.form.getRawValue>>();

  constructor() {
    this.draft.bind(() => this.form.getRawValue(), () => this.form.markAsPristine());
  }

  selectFile(event: Event): void {
    const picker = event.target as HTMLInputElement;
    this.form.controls.file.setValue(picker.files?.item(0) ?? null);
    picker.value = "";
  }

  async submit(): Promise<void> {
    if (this.form.invalid || !this.draft.dirty) return;
    await this.draft.save(async ({ file, storageType }) => {
      if (!file) return false;
      const result = await this.mutation.run(
        () => geex.blobStorage.create({ request: { file, storageType } }, { useMultipart: true }),
        data => !!data.createBlobObject?.id);
      if (!result) return false;
      this.message.success(this.labels.uploadSuccess);
      return true;
    }, "/blob-storage");
  }
}
