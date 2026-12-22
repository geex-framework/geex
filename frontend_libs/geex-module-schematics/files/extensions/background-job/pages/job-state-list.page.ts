import { computed, Component, signal } from "@angular/core";
import type { STColumn } from "@delon/abc/st";
import { geex, ListPageLayoutComponent, RoutedListComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { NzPaginationModule } from "ng-zorro-antd/pagination";
import type { JobExecutionHistory, JobHistoryPage, JobStateItem } from "@geexcode/geex-extensions-background-job";

type Params = {
  pi: number;
  ps: number;
};

@Component({
  selector: "app-background-job-list",
  standalone: true,
  imports: [SharedModule, ListPageLayoutComponent, NzPaginationModule],
  templateUrl: "./job-state-list.page.html",
  styles: [`.failure-summary { display: block; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }`],
})
export class BackgroundJobListPage extends RoutedListComponent<Params, JobStateItem> {
  override routeParamsMappings: RouteParamsMappings<Params> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
  };
  readonly historyJob = signal<JobStateItem | null>(null);
  readonly history = signal<JobHistoryPage>({ items: [], totalCount: 0 });
  readonly historyPage = signal(1);
  readonly historySize = 10;
  readonly historyLoading = signal(false);
  readonly historyFailed = signal(false);
  private historyRequest = 0;
  readonly columns = computed<STColumn<JobStateItem>[]>(() => [
    { title: this.I18N.BackgroundJob.columnJobName, index: "jobName", width: 280, fixed: "left" },
    { title: this.I18N.BackgroundJob.columnCron, index: "cron", width: 168, className: "text-center" },
    { title: this.I18N.BackgroundJob.columnLastExecution, index: "lastExecutionTime", type: "date" },
    { title: this.I18N.BackgroundJob.columnNextExecution, index: "nextExecutionTime", type: "date" },
    {
      title: this.I18N.BackgroundJob.historiesTitle,
      fixed: "right",
      buttons: [{ text: this.I18N.Common.action.view, click: item => this.openHistory(item) }],
    },
  ]);
  readonly historyColumns = computed<STColumn<JobExecutionHistory>[]>(() => [
    { title: this.I18N.BackgroundJob.columnSuccess, index: "isSuccess", type: "yn", width: 96, className: "text-center" },
    { title: this.I18N.BackgroundJob.columnStartedOn, index: "executionStartTime", type: "date", width: 168 },
    { title: this.I18N.BackgroundJob.columnFinishedOn, index: "executionEndTime", type: "date", width: 168 },
    { title: this.I18N.BackgroundJob.columnError, index: "message", width: 364, render: "failureSummary" },
  ]);

  private openHistory(job: JobStateItem) {
    this.historyJob.set(job);
    return this.loadHistory(1);
  }

  closeHistory() {
    this.historyRequest++;
    this.historyJob.set(null);
    this.historyLoading.set(false);
  }

  async loadHistory(page: number) {
    const job = this.historyJob();
    if (!job) return;
    const request = ++this.historyRequest;
    this.historyPage.set(page);
    this.historyLoading.set(true);
    this.historyFailed.set(false);
    this.history.set({ items: [], totalCount: 0 });
    try {
      const result = await geex.backgroundJob.loadJobHistory({
        id: job.id, skip: (page - 1) * this.historySize, take: this.historySize,
      });
      if (request === this.historyRequest) this.history.set(result);
    } catch {
      if (request === this.historyRequest) this.historyFailed.set(true);
    } finally {
      if (request === this.historyRequest) this.historyLoading.set(false);
    }
  }

  override async onRouted(params: Params) {
    this.closeHistory();
    this.title.set(this.I18N.BackgroundJob.listTitle);
    await super.onRouted(params);
  }

  protected override async loadPage(params: Params) {
    return geex.backgroundJob.loadJobStates({
      skip: (params.pi - 1) * params.ps,
      take: params.ps,
    });
  }
}
