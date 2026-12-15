import { GEEX_I18N } from "@geexcode/geex-angular";
import { Component, EventEmitter, Input, Output, inject } from "@angular/core";
import { NzMessageService } from "ng-zorro-antd/message";

import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "approval-option-tags",
  standalone: true,
  imports: [SharedModule],
  template: `
    <div class="option-tags">
      @for (option of value; track $index; let i = $index) {
        <nz-tag nzMode="closeable" (nzOnClose)="remove(i, $event)">
          <input
            nz-input
            class="option-text"
            [attr.aria-label]="I18N.ApprovalFlows.form.option.replace('{number}', '' + (i + 1))"
            [style.width.em]="option.length + 1"
            [ngModel]="option"
            (ngModelChange)="edit(i, $event)"
            (blur)="trim(i)"
            (keydown.enter)="preventSubmit($event)"
            [ngModelOptions]="standalone"
          />
        </nz-tag>
      }
      <input
        nz-input
        class="new-option"
        [attr.aria-label]="I18N.ApprovalFlows.form.newOption"
        [placeholder]="I18N.ApprovalFlows.form.optionHint"
        [(ngModel)]="draft"
        [ngModelOptions]="standalone"
        (keydown.enter)="addOnEnter($event)"
        (blur)="add()"
      />
      <button nz-button nzType="dashed" type="button" (click)="add()"><i nz-icon nzType="plus"></i>{{ I18N.ApprovalFlows.form.addOption }}</button>
    </div>
    <div class="ant-form-item-extra">{{ I18N.ApprovalFlows.form.optionHelp }}</div>
    @if (invalid) {
      <div class="ant-form-item-explain-error" role="alert">{{ I18N.ApprovalFlows.form.invalidOption }}</div>
    }
  `,
  styles: `
    .option-tags {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px;
    }
    nz-tag {
      display: inline-flex;
      align-items: center;
      max-width: 100%;
      margin: 0;
    }
    .option-text {
      min-width: 3ch;
      max-width: min(32ch, 100%);
      padding: 0;
      border: 0;
      background: transparent;
      color: inherit;
    }
    .new-option {
      width: 200px;
      max-width: 100%;
    }
  `,
})
export class ApprovalOptionTagsComponent {
  readonly I18N = inject(GEEX_I18N);
  @Input() value: string[] = [];
  @Output() readonly valueChange = new EventEmitter<string[]>();
  private readonly message = inject(NzMessageService);
  readonly standalone = { standalone: true };
  draft = "";

  get invalid(): boolean {
    return this.value.some(value => !value.trim()) || new Set(this.value).size !== this.value.length;
  }

  preventSubmit(event: Event): void {
    if (!(event as KeyboardEvent).isComposing) event.preventDefault();
  }

  addOnEnter(event: Event): void {
    if ((event as KeyboardEvent).isComposing) return;
    event.preventDefault();
    this.add();
  }

  add(): void {
    const option = this.draft.trim();
    if (!option) return;
    if (this.value.includes(option)) {
      this.message.warning(this.I18N.ApprovalFlows.form.duplicateOption);
      return;
    }
    this.emit([...this.value, option]);
    this.draft = "";
  }

  edit(index: number, option: string): void {
    this.emit(this.value.map((value, i) => (i === index ? option : value)));
  }

  trim(index: number): void {
    if (this.value[index] !== undefined) this.edit(index, this.value[index].trim());
  }

  remove(index: number, event: MouseEvent): void {
    event.preventDefault();
    this.emit(this.value.filter((_, i) => i !== index));
  }

  private emit(value: string[]): void {
    this.value = value;
    this.valueChange.emit(value);
  }
}
