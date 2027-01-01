import { Component, inject } from "@angular/core";
import { NZ_MODAL_DATA } from "ng-zorro-antd/modal";
import { GEEX_I18N } from "./delon/tokens";

export interface GeexFieldChange {
  label: string;
  baseline: unknown;
  latest: unknown;
  draft: unknown;
  changed: boolean;
}

@Component({
  standalone: true,
  selector: "geex-change-review",
  template: `
    <p>{{ data.allow ? labels.comparison : labels.reviewOnly }}</p>
    @if (data.rows.length) {
      <div class="comparison">
        <table>
          <thead><tr>
            <th>{{ labels.field }}</th><th>{{ labels.baseline }}</th>
            <th>{{ labels.latest }}</th><th>{{ labels.draft }}</th>
          </tr></thead>
          <tbody>
            @for (row of data.rows; track $index) {
              <tr>
                <th scope="row">{{ row.label }}</th>
                <td>{{ row.baseline ?? "—" }}</td>
                <td>{{ row.latest ?? "—" }}</td>
                <td><strong>{{ row.changed ? (row.draft ?? "—") : labels.unchanged }}</strong></td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }
  `,
  styles: [`
    .comparison { max-height: 50vh; overflow: auto }
    table { width: 100%; table-layout: fixed; border-collapse: collapse }
    th, td { padding: 8px; border: 1px solid #dedede; text-align: start; vertical-align: top;
             overflow-wrap: anywhere; white-space: pre-wrap }
    thead { background: #f5f6f8; color: #242b36 }
  `],
})
export class ChangeReviewComponent {
  readonly data = inject<{ rows: GeexFieldChange[]; allow: boolean }>(NZ_MODAL_DATA);
  readonly labels = inject(GEEX_I18N).Geex.mutation;
}
