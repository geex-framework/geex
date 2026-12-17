import { computed, Component } from "@angular/core";
import type { STColumn } from "@delon/abc/st";
import { GeexFilterBarComponent, ListPageLayoutComponent, RoutedListComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { BlobAttachment } from "@geexcode/geex-extensions-blob-storage";

type Params = {
  pi: number;
  ps: number;
  filterText: string;
};

@Component({
  selector: "app-blob-storage-list",
  standalone: true,
  imports: [GeexFilterBarComponent, SharedModule, ListPageLayoutComponent],
  templateUrl: "./list.page.html",
})
export class BlobStorageListPage extends RoutedListComponent<Params, BlobAttachment> {
  override routeParamsMappings: RouteParamsMappings<Params> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
    filterText: { position: "queryParams", default: "" },
  };
  readonly columns = computed<STColumn<BlobAttachment>[]>(() => [
    { title: this.I18N.BlobStorage.fileName, index: "fileName", width: 236, fixed: "left" },
    { title: this.I18N.BlobStorage.fileSize, index: "fileSize", width: 132, type: "number" },
    { title: this.I18N.BlobStorage.mimeType, index: "mimeType", width: 260 },
    { title: this.I18N.BlobStorage.storageType, index: "storageType", width: 128, className: "text-center" },
    { title: this.I18N.BlobStorage.createdOn, index: "createdOn", type: "date" },
    {
      title: this.I18N.BlobStorage.actions,
      fixed: "right",
      buttons: [
        { text: this.I18N.Common.action.open, click: item => item.url && window.open(item.url, "_blank") },
        { text: this.I18N.BlobStorage.delete, type: "del", click: item => this.delete(item) },
      ],
    },
  ]);

  override async onRouted(params: Params) {
    this.title.set(this.I18N.BlobStorage.title);
    await super.onRouted(params);
  }

  protected override async loadPage(params: Params) {
    const { blobObjects } = await geex.blobStorage.list({
      filter: params.filterText ? { fileName: { contains: params.filterText } } : undefined,
      skip: (params.pi - 1) * params.ps,
      take: params.ps,
    });
    return blobObjects;
  }

  add(): void {
    void this.tabs.open(["/blob-storage/edit"]);
  }

  async delete(item: BlobAttachment): Promise<void> {
    if (!(await this.mutation.run(
      () => geex.blobStorage.delete({ request: { ids: [item.id], storageType: item.storageType } }),
      data => data.deleteBlobObject === true,
    ))) return;
    this.msgSrv.success(this.I18N.BlobStorage.deleteSuccess);
    this.selection.clear();
    await this.refresh();
  }
}
