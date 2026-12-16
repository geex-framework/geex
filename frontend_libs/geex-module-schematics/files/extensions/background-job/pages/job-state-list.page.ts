import { computed, Component, signal } from "@angular/core";
import type { STColumn } from "@delon/abc/st";
import { geex, ListPageLayoutComponent, RoutedListComponent, type RouteParamsMappings } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { JobExecutionHistory, JobStateItem } from "@geexcode/geex-extensions-background-job";

type Params = {
  pi: number;
  ps: number;
};

@Component({
  selector: "app-background-job-list",
  standalone: true,
  imports: [SharedModule, ListPageLayoutComponent],
  templateUrl: "./job-state-list.page.html",
  styles: [`.failure-summary { white-space: normal; overflow-wrap: anywhere; }`],
})
export class BackgroundJobListPage extends RoutedListComponent<Params, JobStateItem> {
  override routeParamsMappings: RouteParamsMappings<Params> = {
    pi: { position: "queryParams", default: 1 },
    ps: { position: "queryParams", default: 10 },
  };
  readonly historyJob = signal<JobStateItem | null>(null);
  readonly columns = computed<STColumn<JobStateItem>[]>(() => [
    { title: this.I18N.BackgroundJob.columnJobName, index: "jobName" },
    { title: this.I18N.BackgroundJob.columnCron, index: "cron", className: "text-center" },
    { title: this.I18N.BackgroundJob.columnLastExecution, index: "lastExecutionTime", type: "date" },
    { title: this.I18N.BackgroundJob.columnNextExecution, index: "nextExecutionTime", type: "date" },
    {
      title: this.I18N.BackgroundJob.historiesTitle,
      buttons: [{ text: this.I18N.Common.action.view, click: item => this.historyJob.set(item) }],
    },
  ]);
  readonly historyColumns = computed<STColumn<JobExecutionHistory>[]>(() => [
    { title: this.I18N.BackgroundJob.columnSuccess, index: "isSuccess", type: "yn", width: 80, className: "text-center" },
    { title: this.I18N.BackgroundJob.columnStartedOn, index: "executionStartTime", type: "date", width: 156 },
    { title: this.I18N.BackgroundJob.columnFinishedOn, index: "executionEndTime", type: "date", width: 156 },
    { title: this.I18N.BackgroundJob.columnError, index: "message", render: "failureSummary" },
  ]);

  override async onRouted(params: Params) {
    this.historyJob.set(null);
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
