import { NgTemplateOutlet } from "@angular/common";
import { Component, contentChild, inject, input, output, TemplateRef } from "@angular/core";
import { FooterToolbarModule } from "@delon/abc/footer-toolbar";
import { PageHeaderModule } from "@delon/abc/page-header";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzCardModule } from "ng-zorro-antd/card";
import { NzIconModule } from "ng-zorro-antd/icon";
import { NzToolTipModule } from "ng-zorro-antd/tooltip";

import { GEEX_I18N } from "../tokens";

@Component({
  selector: "edit-page-layout",
  standalone: true,
  imports: [NgTemplateOutlet, PageHeaderModule, FooterToolbarModule, NzButtonModule, NzCardModule, NzIconModule, NzToolTipModule],
  styles: [`
    .edit-actions { display: flex; justify-content: center; align-items: center; flex-wrap: wrap; gap: 10px; }
    .fixed { margin-bottom: 72px; }
  `],
  template: `
    <page-header [title]="title()" [extra]="headerExtra()" [action]="headerAction()" />
    <nz-card [class.fixed]="fixedActions()">
      <ng-content />
      @if (!fixedActions()) {
        <div class="edit-actions"><ng-container [ngTemplateOutlet]="actions" /></div>
      }
    </nz-card>
    @if (fixedActions()) {
      <footer-toolbar><ng-container [ngTemplateOutlet]="actions" /></footer-toolbar>
    }
    <ng-template #actions>
      <button nz-button type="button" [disabled]="saving()" (click)="back.emit()">
        <i nz-icon nzType="rollback"></i>{{ backText() ?? labels?.back ?? I18N.Geex.back }}
      </button>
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
export class EditPageLayoutComponent {
  protected readonly I18N = inject(GEEX_I18N);
  protected get labels() {
    return (this.I18N as { Common?: { action?: { back?: string; save?: string } } }).Common?.action;
  }

  readonly title = input.required<string>();
  readonly saving = input(false);
  readonly disabled = input(false);
  readonly disabledHint = input<string>();
  readonly showSave = input(true);
  readonly backText = input<string>();
  readonly saveText = input<string>();
  readonly fixedActions = input(false);
  readonly back = output<void>();
  readonly save = output<void>();

  readonly headerExtra = contentChild<TemplateRef<void>>("headerExtra");
  readonly headerAction = contentChild<TemplateRef<void>>("headerAction");
}
