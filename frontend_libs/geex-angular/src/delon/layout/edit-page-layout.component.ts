import { NgTemplateOutlet } from "@angular/common";
import { Component, inject, input, output } from "@angular/core";
import { FooterToolbarModule } from "@delon/abc/footer-toolbar";
import { GeexPageHeaderComponent, GeexPageLayout } from "./page-header.component";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzCardModule } from "ng-zorro-antd/card";
import { NzIconModule } from "ng-zorro-antd/icon";
import { NzToolTipModule } from "ng-zorro-antd/tooltip";

import { GEEX_I18N } from "../tokens";

@Component({
  selector: "edit-page-layout",
  standalone: true,
  imports: [NgTemplateOutlet, GeexPageHeaderComponent, FooterToolbarModule, NzButtonModule, NzCardModule, NzIconModule, NzToolTipModule],
  styles: [`
    :host { display: block; }
    .edit-actions { display: flex; justify-content: flex-end; align-items: center; flex-wrap: wrap; gap: 8px; margin-top: 12px; }
    .fixed { margin-bottom: 72px; }
  `],
  template: `
    <geex-page-header [title]="title()" [parentUrl]="parentUrl()" [recordName]="recordName()" [recordUrl]="recordUrl()" [tags]="headerTags()" [info]="headerInfo()"
      [action]="headerAction()" [tab]="headerTab()" [showBack]="showBack()" [backDisabled]="saving()"
      [backText]="backText() ?? labels?.back" (back)="back.emit()" />
    <nz-card nzSize="small" [nzLoading]="loading()" data-geex-region="页体.主要内容区域" [class.fixed]="fixedActions()">
      <ng-content />
      @if (!fixedActions()) {
        <div class="edit-actions" data-geex-region="页体.操作栏"><ng-container [ngTemplateOutlet]="actions" /></div>
      }
    </nz-card>
    @if (fixedActions()) {
      <footer-toolbar data-geex-region="页脚.操作栏"><ng-container [ngTemplateOutlet]="actions" /></footer-toolbar>
    }
    <ng-template #actions>
      @if (showSave()) {
        <span nz-tooltip [nzTooltipTitle]="disabledHint()">
          <button nz-button type="button" nzType="primary" [disabled]="disabled() || saving()"
                  [nzLoading]="saving()" (click)="save.emit()">
            <i nz-icon nzType="save"></i>{{ saveText() ?? labels?.save ?? I18N.Geex.save }}
          </button>
        </span>
      }
      <ng-content select="[editActions]" />
    </ng-template>
  `,
})
export class EditPageLayoutComponent extends GeexPageLayout {
  protected readonly I18N = inject(GEEX_I18N);
  protected get labels() {
    return (this.I18N as { Common?: { action?: { back?: string; save?: string } } }).Common?.action;
  }

  readonly recordName = input<string | null>();
  readonly recordUrl = input<string>();
  readonly showBack = input(true);
  readonly loading = input(false);
  readonly saving = input(false);
  readonly disabled = input(false);
  readonly disabledHint = input<string>();
  readonly showSave = input(true);
  readonly backText = input<string>();
  readonly saveText = input<string>();
  readonly fixedActions = input(false);
  readonly back = output<void>();
  readonly save = output<void>();
}
