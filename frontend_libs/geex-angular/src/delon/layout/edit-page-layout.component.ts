import { NgTemplateOutlet } from "@angular/common";
import { afterRenderEffect, Component, computed, DestroyRef, ElementRef, inject, input, output, signal, type Signal, viewChild, ViewEncapsulation } from "@angular/core";
import type { FormGroup } from "@angular/forms";
import { FooterToolbarModule } from "@delon/abc/footer-toolbar";
import { GeexPageHeaderComponent, GeexPageLayout } from "./page-header.component";
import { observeBlockSize } from "./observe-block-size";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzCardModule } from "ng-zorro-antd/card";
import { NzIconModule } from "ng-zorro-antd/icon";
import { NzSpinModule } from "ng-zorro-antd/spin";
import { NzToolTipModule } from "ng-zorro-antd/tooltip";

import type { GeexEditConflict } from "../../edit-conflict";
import { acceptForm } from "../../extensions/form-changes";
import { reviewMutationLayout } from "../../mutation-draft";
import { GEEX_I18N } from "../tokens";

@Component({
  selector: "edit-page-layout",
  standalone: true,
  imports: [NgTemplateOutlet, GeexPageHeaderComponent, FooterToolbarModule, NzButtonModule, NzCardModule, NzIconModule, NzSpinModule, NzToolTipModule],
  encapsulation: ViewEncapsulation.None,
  styleUrl: "./edit-page-layout.component.css",
  template: `
    <geex-page-header [attr.inert]="saving() ? '' : null" [title]="title()" [parentUrl]="parentUrl()" [recordName]="recordName()" [recordUrl]="recordUrl()" [tags]="headerTags()" [info]="headerInfo()"
      [pageType]="recordName() === null ? 'create' : 'edit'"
      [action]="headerAction()" [tab]="headerTab()" [showBack]="showBack()" [backDisabled]="saving()"
      [backText]="backText() ?? labels?.back" (back)="back.emit()" />
    <nz-card nzSize="small" [nzLoading]="loading()" data-geex-region="页体.主要内容区域">
      <nz-spin [nzSpinning]="saving()">
        <div [attr.inert]="saving() ? '' : null"><ng-content /></div>
      </nz-spin>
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
        <div class="geex-edit-extra" [attr.inert]="saving() ? '' : null"><ng-content select="[editActions]" /></div>
        @if (showSave()) {
          <div class="geex-edit-buttons">
            @if (conflict()?.has(form())) {
              <button nz-button type="button" [disabled]="saving() || loading()" (click)="conflict()?.retry(form())">
                <i nz-icon nzType="reload"></i>{{ I18N.Geex.mutation.refreshData }}
              </button>
            }
            <span nz-tooltip [nzTooltipTitle]="disabledHint()">
              <button nz-button type="button" nzType="primary" [disabled]="!canSave"
                      [nzLoading]="saving()" (click)="submit()">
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
export class EditPageLayoutComponent<TForm extends FormGroup = FormGroup> extends GeexPageLayout {
  protected readonly I18N = inject(GEEX_I18N);
  protected get labels() {
    return (this.I18N as { Common?: { action?: { back?: string; save?: string; cancel?: string } } }).Common?.action;
  }

  readonly recordName = input<string | null>();
  readonly recordUrl = input<string>();
  readonly showBack = input(true);
  readonly loading = input(false);
  readonly form = input.required<TForm>();
  readonly saveAction = input.required<(form: NoInfer<TForm>) => Promise<boolean>>();
  // A route guard can run before Angular propagates a parent template's next boolean value.
  readonly busy = input<Signal<boolean>>();
  readonly conflict = input<GeexEditConflict>();
  private readonly submitting = signal(false);
  readonly saving = computed(() => this.submitting() || !!this.busy()?.() || !!this.conflict()?.refreshing());
  readonly disabled = input(false);
  readonly disabledHint = input<string>();
  readonly showSave = input(true);
  readonly backText = input<string>();
  readonly saveText = input<string>();
  readonly fixedActions = input(true);
  readonly back = output<void>();
  readonly saved = output<void>();
  private readonly lifetime = inject(DestroyRef);

  protected get canSave(): boolean {
    return this.showSave() && !this.loading() && !this.disabled() && !this.saving() && this.form().valid;
  }

  async submit(): Promise<void> {
    if (this.lifetime.destroyed || this.saving() || this.loading()) return;
    const form = this.form();
    const conflict = this.conflict();
    if (conflict?.has(form)) {
      await conflict.retry(form);
      return;
    }
    if (!this.canSave) return;
    this.submitting.set(true);
    try {
      // A save action may request a preview or confirmation before it reaches mutation.run().
      const review = reviewMutationLayout(this);
      if (review) {
        await review;
        return;
      }
      if (!await this.saveAction()(form) || this.lifetime.destroyed || this.form() !== form) return;
      acceptForm(form);
    } finally {
      this.submitting.set(false);
    }
    // The route guard must see a pristine form and a completed request before navigation.
    this.saved.emit();
  }

  private readonly footer = viewChild("footer", { read: ElementRef<HTMLElement> });

  constructor() {
    super();
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    afterRenderEffect(onCleanup => {
      const footer = this.footer()?.nativeElement;
      if (!footer) return;
      // Projected business actions can wrap as the viewport or the record state changes.
      const stop = observeBlockSize(footer, height => {
        host.style.paddingBlockEnd = `${height}px`;
      });
      onCleanup(() => {
        stop();
        host.style.removeProperty("padding-block-end");
      });
    });
  }
}
