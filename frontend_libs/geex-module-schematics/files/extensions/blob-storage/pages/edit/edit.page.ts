import { EditPageLayoutComponent, GEEX_I18N, GeexMutation } from "@geexcode/geex-angular";
import { Component, inject } from "@angular/core";
import { FormControl, FormGroup, Validators } from "@angular/forms";
import { Router } from "@angular/router";
import { NzMessageService } from "ng-zorro-antd/message";
import { BlobStorageType } from "@/gql";
import { SharedModule } from "@/shared/shared.module";
import { createBlobObject } from "../../graphql/operations.gql";

@Component({
  selector: "app-blob-storage-edit",
  standalone: true,
  imports: [SharedModule, EditPageLayoutComponent],
  templateUrl: "./edit.page.html",
})
export class BlobStorageEditPage {
  readonly labels = inject(GEEX_I18N).BlobStorage;
  readonly mutation = new GeexMutation();
  private readonly message = inject(NzMessageService);
  readonly router = inject(Router);
  readonly storageTypes = Object.values(BlobStorageType);
  readonly form = new FormGroup({
    file: new FormControl<File | null>(null, Validators.required),
    storageType: new FormControl<BlobStorageType>(BlobStorageType.FileSystem, { nonNullable: true }),
  });

  selectFile(event: Event): void {
    this.form.controls.file.setValue((event.target as HTMLInputElement).files?.item(0) ?? null);
  }

  async submit(): Promise<void> {
    if (this.form.invalid || !this.form.controls.file.value) return;
    if (!(await this.mutation.run(
      createBlobObject,
      {
        request: {
          file: this.form.controls.file.value as never,
          storageType: this.form.controls.storageType.value,
        },
      },
      data => !!data.createBlobObject?.id,
    ))) return;
    this.message.success(this.labels.uploadSuccess);
    await this.router.navigate(["/blob-storage"]);
  }
}
