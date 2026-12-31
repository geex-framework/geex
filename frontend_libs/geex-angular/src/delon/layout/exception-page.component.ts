import { ChangeDetectionStrategy, Component, input } from "@angular/core";
import { NzResultModule, type NzExceptionStatusType } from "ng-zorro-antd/result";

@Component({
  selector: "geex-exception-page",
  standalone: true,
  imports: [NzResultModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nz-result [nzStatus]="illustration()">
      <div nz-result-title>
        <h1>{{ heading() }}</h1>
      </div>
      <div nz-result-subtitle>
        {{ description() }}
        <ng-content select="[context]" />
      </div>
      <div nz-result-extra>
        <div class="actions"><ng-content /></div>
      </div>
    </nz-result>
  `,
  styles: `
    :host {
      display: grid;
      min-height: 100dvh;
      place-items: center;
      overflow-wrap: anywhere;
    }
    nz-result { width: min(100%, 40rem); min-width: 0; padding: 32px 16px; }
    h1 { margin: 0 0 6px; font-size: 24px; line-height: 1.4; color: inherit; font-weight: 600; }
    .actions { display: flex; justify-content: center; gap: 12px; flex-wrap: wrap; margin: 0; }
  `,
})
export class GeexExceptionPageComponent {
  readonly illustration = input.required<NzExceptionStatusType>();
  readonly heading = input.required<string>();
  readonly description = input.required<string>();
}
