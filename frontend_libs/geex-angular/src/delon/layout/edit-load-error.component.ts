import { Component, inject, input, output } from "@angular/core";
import { NzAlertModule } from "ng-zorro-antd/alert";
import { NzButtonModule } from "ng-zorro-antd/button";
import { GEEX_I18N } from "../tokens";

@Component({
  selector: "geex-edit-load-error",
  standalone: true,
  imports: [NzAlertModule, NzButtonModule],
  template: `
    <nz-alert nzType="warning" nzShowIcon [nzMessage]="labels.editLoadFailed" [nzAction]="actions" />
    <ng-template #actions>
      <button type="button" nz-button nzType="link" (click)="retry.emit()">{{ labels.refresh }}</button>
      @if (showBack()) {
        <button type="button" nz-button nzType="link" (click)="back.emit()">{{ labels.back }}</button>
      }
    </ng-template>
  `,
})
export class EditLoadErrorComponent {
  protected readonly labels = inject(GEEX_I18N).Geex;
  readonly showBack = input(true);
  readonly retry = output<void>();
  readonly back = output<void>();
}
