import { Component, inject, Input, OnInit, signal } from "@angular/core";
import { GEEX_I18N } from "@geexcode/geex-angular";
import { Apollo } from "apollo-angular";

import { SharedModule } from "@/shared/shared.module";
import { userChangeRecords, type userChangeRecordsResult } from "../../graphql/user.operations.gql";

type HistoryPage = NonNullable<userChangeRecordsResult["userChangeRecords"]>;
type HistoryRecord = NonNullable<NonNullable<HistoryPage["items"]>[number]>;

@Component({
  standalone: true,
  imports: [SharedModule],
  template: `
    <strong>{{ username }}</strong>
    <nz-table nzSize="small" [nzData]="records()" [nzLoading]="loading()" [nzFrontPagination]="false"
      [nzPageSize]="size" [nzPageIndex]="page()" [nzTotal]="total()" [nzHideOnSinglePage]="true"
      (nzPageIndexChange)="load($event)">
      <thead><tr>
        <th nzAlign="center">{{ labels.occurredAt }}</th>
        <th nzAlign="center">{{ labels.actor }}</th>
        <th nzAlign="center">{{ labels.source }}</th>
        <th nzAlign="center">{{ labels.field }}</th>
        <th nzAlign="center">{{ labels.before }}</th>
        <th nzAlign="center">{{ labels.after }}</th>
      </tr></thead>
      <tbody>
        @for (record of records(); track record.id) {
          @for (change of record.changes; track change.key) {
            <tr>
              @if ($first) {
                <td nzAlign="center" [attr.rowspan]="record.changes.length">{{ record.occurredAt | date:'yyyy-MM-dd HH:mm:ss' }}</td>
                <td [attr.rowspan]="record.changes.length">{{ record.actorName }}</td>
                <td nzAlign="center" [attr.rowspan]="record.changes.length">{{ record.source }}</td>
              }
              <td nzAlign="center">{{ change.label }}</td>
              <td [nzAlign]="alignment(change.key)">{{ change.before.join(', ') || '-' }}</td>
              <td [nzAlign]="alignment(change.key)">{{ change.after.join(', ') || '-' }}</td>
            </tr>
          }
        }
      </tbody>
    </nz-table>
  `,
})
export class UserHistoryModalComponent implements OnInit {
  @Input() userId!: string;
  @Input() username!: string;
  private readonly apollo = inject(Apollo);
  readonly labels = inject(GEEX_I18N).Identity.user;
  readonly records = signal<HistoryRecord[]>([]);
  readonly loading = signal(false);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly size = 10;

  ngOnInit() {
    void this.load(1);
  }

  alignment(key: string) {
    return key === "isEnable" || key === "deactivationDate" ? "center" : "left";
  }

  async load(page: number) {
    this.page.set(page);
    this.loading.set(true);
    try {
      const { data } = await this.apollo.query({
        query: userChangeRecords,
        variables: { userId: this.userId, skip: (page - 1) * this.size, take: this.size },
        fetchPolicy: "no-cache",
      }).firstValuePromise();
      if (this.page() !== page) return;
      this.records.set((data.userChangeRecords?.items ?? []).filter(item => item != null));
      this.total.set(data.userChangeRecords?.totalCount ?? 0);
    } catch {
      // The Apollo error link reports failed queries.
      if (this.page() === page) this.records.set([]);
    } finally {
      if (this.page() === page) this.loading.set(false);
    }
  }
}
