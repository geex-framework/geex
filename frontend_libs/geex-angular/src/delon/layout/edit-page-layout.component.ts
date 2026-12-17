import { NgTemplateOutlet } from "@angular/common";
import { afterRenderEffect, Component, ElementRef, inject, input, output, viewChild, ViewEncapsulation } from "@angular/core";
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
  encapsulation: ViewEncapsulation.None,
  styleUrl: "./edit-page-layout.component.css",
  template: `
    <geex-page-header [title]="title()" [parentUrl]="parentUrl()" [recordName]="recordName()" [recordUrl]="recordUrl()" [tags]="headerTags()" [info]="headerInfo()"
      [action]="headerAction()" [tab]="headerTab()" [showBack]="showBack()" [backDisabled]="saving()"
      [backText]="backText() ?? labels?.back" (back)="back.emit()" />
    <nz-card nzSize="small" [nzLoading]="loading()" data-geex-region="页体.主要内容区域">
      <ng-content />
      @if (!fixedActions()) {
        <ng-container [ngTemplateOutlet]="actions" />
      }
    </nz-card>
    @if (fixedActions()) {
      <footer-toolbar #footer data-geex-region="页脚.操作栏">
        <ng-container [ngTemplateOutlet]="actions" />
      </footer-toolbar>
    }
    <ng-template #actions>
      <div class="geex-edit-actions" [attr.data-geex-region]="fixedActions() ? null : '页体.操作栏'">
        <div class="geex-edit-extra"><ng-content select="[editActions]" /></div>
        @if (showSave()) {
          <div class="geex-edit-buttons">
            <span nz-tooltip [nzTooltipTitle]="disabledHint()">
              <button nz-button type="button" nzType="primary" [disabled]="disabled() || saving()"
                      [nzLoading]="saving()" (click)="save.emit()">
                <i nz-icon nzType="save"></i>{{ saveText() ?? labels?.save ?? I18N.Geex.save }}
              </button>
            </span>
            @if (showBack()) {
              <button nz-button type="button" [disabled]="saving()" (click)="back.emit()">
                <i nz-icon nzType="close"></i>{{ labels?.cancel ?? I18N.Geex.cancel }}
              </button>
            }
          </div>
        }
      </div>
    </ng-template>
  `,
})
export class EditPageLayoutComponent extends GeexPageLayout {
  protected readonly I18N = inject(GEEX_I18N);
  protected get labels() {
    return (this.I18N as { Common?: { action?: { back?: string; save?: string; cancel?: string } } }).Common?.action;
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
  readonly fixedActions = input(true);
  readonly back = output<void>();
  readonly save = output<void>();

  private readonly footer = viewChild("footer", { read: ElementRef<HTMLElement> });

  constructor() {
    super();
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    afterRenderEffect(onCleanup => {
      const footer = this.footer()?.nativeElement;
      if (!footer) return;
      // Projected business actions can wrap as the viewport or the record state changes.
      const observer = new ResizeObserver(([entry]) => {
        host.style.paddingBlockEnd = `${entry.borderBoxSize[0].blockSize}px`;
      });
      observer.observe(footer, { box: "border-box" });
      onCleanup(() => {
        observer.disconnect();
        host.style.removeProperty("padding-block-end");
      });
    });
  }
}
