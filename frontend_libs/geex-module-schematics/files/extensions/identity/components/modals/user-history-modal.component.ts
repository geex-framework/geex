import { Component, inject, Input, OnInit, signal } from "@angular/core";
import { GEEX_I18N, requireListPage } from "@geexcode/geex-angular";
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
    <nz-table nzTableLayout="fixed" [nzScroll]="{ x: '864px' }" nzSize="small" [nzData]="records()" [nzLoading]="loading()" [nzFrontPagination]="false"
      [nzPageSize]="size" [nzPageIndex]="page()" [nzTotal]="total()" [nzHideOnSinglePage]="true"
      (nzPageIndexChange)="load($event)">
      <thead><tr>
        <th nzAlign="center" nzWidth="168px" nzLeft>{{ labels.occurredAt }}</th>
        <th nzAlign="center" nzWidth="120px">{{ labels.actor }}</th>
        <th nzAlign="center" nzWidth="116px">{{ labels.source }}</th>
        <th nzAlign="center" nzWidth="104px">{{ labels.field }}</th>
        <th nzAlign="center" nzWidth="178px">{{ labels.before }}</th>
        <th nzAlign="center" nzWidth="178px">{{ labels.after }}</th>
      </tr></thead>
      <tbody>
        @for (record of records(); track record.id) {
          @for (change of record.changes; track change.key) {
            <tr>
              @if ($first) {
                <td nzLeft nzAlign="center" [attr.rowspan]="record.changes.length">{{ record.occurredAt | date:'yyyy-MM-dd HH:mm:ss' }}</td>
                <td nzEllipsis [title]="record.actorName" [attr.rowspan]="record.changes.length">{{ record.actorName }}</td>
                <td nzEllipsis [title]="record.source" nzAlign="center" [attr.rowspan]="record.changes.length">{{ record.source }}</td>
              }
              <td nzEllipsis [title]="change.label" nzAlign="center">{{ change.label }}</td>
              @let before = change.before.join(', ') || '-';
              @let after = change.after.join(', ') || '-';
              <td nzEllipsis nz-tooltip [nzTooltipTitle]="before" [nzAlign]="alignment(change.key)">{{ before }}</td>
              <td nzEllipsis nz-tooltip [nzTooltipTitle]="after" [nzAlign]="alignment(change.key)">{{ after }}</td>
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
        errorPolicy: "none",
        variables: { userId: this.userId, skip: (page - 1) * this.size, take: this.size },
        fetchPolicy: "no-cache",
      }).firstValuePromise();
      if (this.page() !== page) return;
      const result = requireListPage(data.userChangeRecords);
      this.records.set(result.items.filter(item => item != null));
      this.total.set(result.totalCount);
    } catch {
      // The Apollo error link reports failed queries.
      if (this.page() === page) this.records.set([]);
    } finally {
      if (this.page() === page) this.loading.set(false);
    }
  }
}
