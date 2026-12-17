

import { Component } from "@angular/core";
import { CommonModule } from "@angular/common";
import { ControlUIWidget, toBool } from "@delon/form";
import { DelonFormModule } from "@delon/form";
import { SFUploadWidgetSchema } from "@delon/form/widgets/upload";
import { deepGet } from "@delon/util/other";
import { NzSafeAny } from "ng-zorro-antd/core/types";
import { NzMessageService } from "ng-zorro-antd/message";
import { NzModalService } from "ng-zorro-antd/modal";
import { NzUploadChangeParam, NzUploadFile, NzUploadXHRArgs } from "ng-zorro-antd/upload";
import { NzUploadModule } from "ng-zorro-antd/upload";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzIconModule } from "ng-zorro-antd/icon";
import { from, Observable, Subscription } from "rxjs";

import { GEEX_I18N, geex } from "@geexcode/geex-angular";
import { attachBlob } from "@geexcode/geex-extensions-blob-storage";
import { completedUploads, UploadFiles } from "../../components/upload/blob-upload";

export type GeexUploadWidgetSchema = SFUploadWidgetSchema & {
  valueEmitType?: "id" | "file";
  idReName: string;
  customFileSize: number;
  deleteRemoteFile?: Observable<boolean>;
  storageType?: string;
};

@Component({
  selector: "sf-widget-upload",
  template: `<sf-item-wrap [id]="id" [schema]="schema" [ui]="ui" [showError]="showError" [error]="error" [showTitle]="schema.title">
    <nz-upload
      [nzType]="$any(ui.type)"
      [(nzFileList)]="fileList"
      [nzDisabled]="ui.readOnly"
      [nzAction]="ui.action"
      [nzDirectory]="ui.directory"
      [nzOpenFileDialogOnClick]="ui.openFileDialogOnClick"
      [nzAccept]="ui.accept"
      [nzLimit]="ui.limit"
      [nzFilter]="$any(ui.filter)"
      [nzSize]="ui.fileSize"
      [nzFileType]="ui.fileType"
      [nzHeaders]="ui.headers"
      [nzData]="ui.data"
      [nzListType]="$any(ui.listType)"
      [nzMultiple]="ui.multiple"
      [nzName]="$any(ui.name)"
      [nzShowUploadList]="ui.showUploadList"
      [nzWithCredentials]="ui.withCredentials"
      [nzBeforeUpload]="$any(ui.beforeUpload)"
      [nzCustomRequest]="$any(ui.customRequest)"
      [nzRemove]="ui.remove || handleRemove"
      [nzPreview]="handlePreview"
      [nzPreviewFile]="ui.previewFile"
      [nzDownload]="ui.download"
      [nzTransformFile]="ui.transformFile"
      (nzChange)="change($event)"
      [nzShowButton]="fileList.length < (ui.limitFileCount ?? 999)"
    >
      @switch (btnType) {
        @case ("plus") {
          <i nz-icon nzType="plus"></i>
          <div class="ant-upload-text" [innerHTML]="ui.text"></div>
        }
        @case ("drag") {
          <p class="ant-upload-drag-icon"><i nz-icon nzType="uinbox"></i></p>
          <p class="ant-upload-text" [innerHTML]="ui.text"></p>
          <p class="ant-upload-hint" [innerHTML]="ui.hint"></p>
        }
        @default {
          <button type="button" nz-button [disabled]="disabled">
            <i nz-icon nzType="upload"></i>
            <span [innerHTML]="ui.text"></span>
          </button>
        }
      }
    </nz-upload>
  </sf-item-wrap>`,
  standalone: true,
  imports: [DelonFormModule, NzUploadModule, NzButtonModule, NzIconModule],
})
export class GeexUploadWidget extends ControlUIWidget<GeexUploadWidgetSchema> {
  static readonly KEY = "geex-upload";

  private readonly files = new UploadFiles();
  get fileList(): NzUploadFile[] {
    return this.files.list();
  }
  set fileList(value: NzUploadFile[]) {
    this.files.list.set(value);
  }
  btnType = "";

  ngOnInit(): void {
    const {
      type,
      text,
      hint,
      action,
      accept,
      limit,
      filter,
      fileSize,
      customFileSize,
      deleteRemoteFile,
      fileType,
      listType,
      multiple,
      name,
      showUploadList,
      withCredentials,
      beforeUpload,
      customRequest,
      directory,
      openFileDialogOnClick,
      limitFileCount,
      valueEmitType,
      idReName,
      storageType,
    } = this.ui as GeexUploadWidgetSchema;

    const blobStorage = geex.blobStorage;
    const defaultStorageType = blobStorage.defaultStorageType;
    const I18N = this.injector.get(GEEX_I18N);

    const res: GeexUploadWidgetSchema = {
      type: type || "select",
      text: text || I18N.BlobStorage.uploadClick,
      action: action || "",
      accept: accept || "",
      directory: toBool(directory, false),
      openFileDialogOnClick: toBool(openFileDialogOnClick, true),
      limit: limit == null ? 0 : +limit,
      filter: filter == null ? [] : filter,
      fileSize: fileSize == null ? 0 : +fileSize,
      customFileSize: customFileSize == null ? 0 : +customFileSize,
      deleteRemoteFile,
      fileType: fileType || "",
      listType: listType || "text",
      multiple: toBool(multiple, false),
      name: name || "file",
      showUploadList: showUploadList == null ? true : showUploadList,
      withCredentials: toBool(withCredentials, false),
      spanLabel: this.ui.spanLabel || 5,
      spanControl: this.ui.spanControl || 19,
      beforeUpload:
        typeof beforeUpload === "function"
          ? beforeUpload
          : args => {
              if (customFileSize == 0 || customFileSize == null) {
                return true;
              }
              if ((args.size ?? 0) / 1024 > customFileSize) {
                this.injector.get(NzMessageService).error(I18N.BlobStorage.fileSizeExceeded.replace("{size}", String(customFileSize)));
                return false;
              }
              return true;
            },
      customRequest:
        typeof customRequest === "function"
          ? customRequest
          : (args: NzUploadXHRArgs) => {
              const postFile = args.postFile;
              if (!(postFile instanceof Blob)) {
                return Subscription.EMPTY;
              }
              return attachBlob(blobStorage, postFile, args.file.name, storageType ?? defaultStorageType).subscribe({
                next: blob => {
                  args.onSuccess?.(blob, args.file, null);
                },
                error: error => args.onError?.(error, args.file),
              });
            },
      urlReName: "url",
      limitFileCount: limitFileCount || 999,
      valueEmitType,
      idReName: idReName || "id",
      storageType: storageType ?? defaultStorageType,
      download: file => {
        window.open(file.url, "_blank");
      },
    };
    if (res.listType === "picture-card") {
      this.btnType = "plus";
    }
    if (res.type === "drag") {
      res.listType = undefined;
      this.btnType = "drag";
      res.text = text || I18N.BlobStorage.uploadDragText;
      res.hint = hint || I18N.BlobStorage.uploadDragHint;
    }
    this.ui = res;
    this.defaultStorageType = defaultStorageType;
  }

  private defaultStorageType = "";

  change(args: NzUploadChangeParam): void {
    if (this.ui.change) this.ui.change(args);
    if (args.type !== "success") return;
    this.fileList = args.fileList;
    this._setValue(this.fileList);
  }

  override reset(value: string | Array<string | NzUploadFile> | null): void {
    if (this.ui.fileList?.length) {
      throw new Error("不支持通过filelist传值, 请根据valueEmitType直接设置formdata为blobObjectId或者file对象");
    }
    const byId = this.ui.valueEmitType === "id";
    this.files.reset(value, byId, !!this.ui.multiple);
    if (value == null) {
      this.setValue([]);
    } else if (byId) {
      if (this.schema.transformIn) this.setValue(this.schema.transformIn(value));
    } else {
      this.formProperty._value = this.pureValue(this.fileList);
      this.formProperty.updateValueAndValidity({ onlySelf: true, emitValueEvent: false, emitValidator: false });
      this.detectChanges(true);
    }
  }

  private _getValue(file: NzUploadFile): NzSafeAny {
    if (this.ui.valueEmitType == "id") {
      return file.uid;
    }
    return deepGet(file.response, this.ui.resReName, file.response);
  }

  private pureValue(fileList: NzUploadFile[]): any[] {
    const res = completedUploads(fileList, this.ui.idReName, this.ui.urlReName).map(file => this._getValue(file));
    if (this.schema.transformOut) {
      return this.schema.transformOut(res);
    }
    return res;
  }

  private _setValue(fileList: NzUploadFile[]): void {
    this.setValue(this.pureValue(fileList));
  }

  handleRemove = (file: NzUploadFile): Observable<boolean> =>
    from(
      (async () => {
        const deleteRemote = this.ui.deleteRemoteFile;
        if (deleteRemote && (await deleteRemote.firstValuePromise()) === true) {
          if (!file.uid) return false;
          try {
            await geex.blobStorage.delete({
              request: { ids: [file.uid], storageType: this.ui.storageType ?? this.defaultStorageType },
            });
          } catch {
            return false;
          }
        }
        this.fileList = this.fileList.filter(f => f.uid !== file.uid);
        this._setValue(this.fileList);
        return true;
      })(),
    );

  handlePreview = (file: NzUploadFile) => {
    if (this.ui.preview) {
      this.ui.preview(file);
      return;
    }
    const _url = file.thumbUrl || file.url;
    if (!_url) {
      return;
    }
    this.injector.get<NzModalService>(NzModalService).create({
      nzContent: `<img src="${_url}" class="img-fluid" />`,
      nzFooter: null,
    });
  };
}
