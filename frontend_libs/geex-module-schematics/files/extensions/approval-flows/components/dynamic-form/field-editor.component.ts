import { GEEX_I18N } from "@geexcode/geex-angular";
import { inject, Component, EventEmitter, Input, Output } from "@angular/core";

import { approvalFieldTypes, ApprovalUiField } from "./form-model";
import { ApprovalOptionTagsComponent } from "./option-tags.component";

import { ApprovalFormFieldType } from "@/gql";
import { SharedModule } from "@/shared/shared.module";

@Component({
  selector: "approval-field-editor",
  standalone: true,
  imports: [SharedModule, ApprovalOptionTagsComponent],
  template: `
    @for (field of value; track field.key; let i = $index) {
      <nz-card class="mb-sm" nzSize="small" [nzTitle]="I18N.ApprovalFlows.form.field.replace('{number}', '' + (i + 1))" [nzExtra]="actions">
        <ng-template #actions>
          <button nz-button nzType="text" type="button" [disabled]="i === 0" (click)="move(i, -1)" [attr.aria-label]="I18N.ApprovalFlows.form.moveUp"
            ><i nz-icon nzType="arrow-up"></i
          ></button>
          <button nz-button nzType="text" type="button" [disabled]="i === value.length - 1" (click)="move(i, 1)" [attr.aria-label]="I18N.ApprovalFlows.form.moveDown"
            ><i nz-icon nzType="arrow-down"></i
          ></button>
          <button nz-button nzType="text" nzDanger type="button" (click)="remove(i)">{{ I18N.Common.action.delete }}</button>
        </ng-template>
        <div nz-row [nzGutter]="16">
          <div nz-col [nzXs]="24" [nzMd]="12" [nzLg]="8">
            <nz-form-item
              ><nz-form-label nzRequired>{{ I18N.ApprovalFlows.form.name }}</nz-form-label
              ><nz-form-control>
                <input
                  nz-input
                  [ngModel]="field.name"
                  (ngModelChange)="update(i, 'name', $event)"
                  [ngModelOptions]="standalone"
                /> </nz-form-control
            ></nz-form-item>
          </div>
          <div nz-col [nzXs]="24" [nzMd]="12" [nzLg]="8">
            <nz-form-item
              ><nz-form-label>{{ I18N.ApprovalFlows.form.control }}</nz-form-label
              ><nz-form-control>
                <nz-select
                  [ngModel]="field.type"
                  (ngModelChange)="update(i, 'type', $event)"
                  [ngModelOptions]="standalone"
                  style="width:100%"
                >
                  @for (type of types; track type.value) {
                    <nz-option [nzValue]="type.value" [nzLabel]="I18N.ApprovalFlows.form.types[type.label]" />
                  }
                </nz-select> </nz-form-control
            ></nz-form-item>
          </div>
          <div nz-col [nzXs]="24" [nzMd]="12" [nzLg]="8">
            <nz-form-item>
              <nz-form-label>{{ I18N.ApprovalFlows.form.settings }}</nz-form-label>
              <nz-form-control>
                <label nz-checkbox [ngModel]="field.required" (ngModelChange)="update(i, 'required', $event)" [ngModelOptions]="standalone"
                  >{{ I18N.ApprovalFlows.form.required }}</label
                >
                @if (flow) {
                  <label
                    nz-checkbox
                    [ngModel]="field.allowEdit"
                    (ngModelChange)="update(i, 'allowEdit', $event)"
                    [ngModelOptions]="standalone"
                    >{{ I18N.ApprovalFlows.form.editable }}</label
                  >
                }
              </nz-form-control>
            </nz-form-item>
          </div>
          @if (field.type === kind.Select || field.type === kind.MultiSelect) {
            <div nz-col [nzSpan]="24"
              ><nz-form-item
                ><nz-form-label nzRequired>{{ I18N.ApprovalFlows.form.options }}</nz-form-label
                ><nz-form-control>
                  <approval-option-tags
                    [value]="field.options"
                    (valueChange)="update(i, 'options', $event)" /></nz-form-control></nz-form-item
            ></div>
          }
        </div>
      </nz-card>
    }
    <button nz-button type="button" (click)="add()"><i nz-icon nzType="plus"></i>{{ I18N.ApprovalFlows.form.add }}</button>
  `,
})
export class ApprovalFieldEditorComponent {
  readonly I18N = inject(GEEX_I18N);
  @Input() value: ApprovalUiField[] = [];
  @Input() flow = false;
  @Output() readonly valueChange = new EventEmitter<ApprovalUiField[]>();
  readonly types = approvalFieldTypes;
  readonly kind = ApprovalFormFieldType;
  readonly standalone = { standalone: true };

  add(): void {
    this.emit([
      ...this.value,
      {
        key: crypto.randomUUID(),
        name: "",
        type: this.kind.Text,
        required: false,
        options: [],
        ...(this.flow ? { allowEdit: false } : {}),
      },
    ]);
  }
  remove(index: number): void {
    this.emit(this.value.filter((_, i) => i !== index));
  }
  move(index: number, direction: number): void {
    const fields = [...this.value];
    [fields[index], fields[index + direction]] = [fields[index + direction], fields[index]];
    this.emit(fields);
  }
  update(index: number, key: string, value: unknown): void {
    this.emit(this.value.map((field, i) => (i === index ? { ...field, [key]: value } : field)));
  }
  private emit(value: ApprovalUiField[]): void {
    this.value = value;
    this.valueChange.emit(value);
  }
}
