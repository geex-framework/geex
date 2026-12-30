import { EditPageLayoutComponent, geex, RoutedEditComponent } from "@geexcode/geex-angular";
import { Component } from "@angular/core";
import { FormControl, FormGroup, Validators } from "@angular/forms";
import { BlobStorageType } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "app-blob-storage-edit",
  standalone: true,
  imports: [SharedModule, EditPageLayoutComponent],
  templateUrl: "./edit.page.html",
})
export class BlobStorageEditPage extends RoutedEditComponent {
  override routeParamsMappings = {};
  get labels() { return this.I18N.BlobStorage; }
  readonly storageTypes = Object.values(BlobStorageType);
  readonly form = new FormGroup({
    file: new FormControl<File | null>(null, Validators.required),
    storageType: new FormControl<BlobStorageType>(BlobStorageType.FileSystem, { nonNullable: true }),
  });

  override onRouted(): void {
    this.title.set(this.labels.upload);
  }

  selectFile(event: Event): void {
    const picker = event.target as HTMLInputElement;
    this.form.controls.file.setValue(picker.files?.item(0) ?? null);
    this.form.controls.file.markAsDirty();
    picker.value = "";
  }

  readonly save = async (): Promise<boolean> => {
    const { file, storageType } = this.form.getRawValue();
    if (!file || !this.form.dirty) return false;
    const result = await this.mutation.run(
      context => geex.blobStorage.create({ request: { file, storageType } }, { ...context, useMultipart: true }),
      data => !!data.createBlobObject?.id, { createFor: () => this.form });
    if (!result) return false;
    this.msgSrv.success(this.labels.uploadSuccess);
    return true;
  };
}
