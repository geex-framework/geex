import { Injector } from "@angular/core";
import { Apollo } from "apollo-angular";
import { requireListPage } from "@geexcode/geex-angular";
import { firstValueFrom } from "rxjs";
import { GQL_JOB_HISTORY, GQL_JOB_STATE } from "./graphql";
import type { BackgroundJobModule } from "./background-job.types";

export function createBackgroundJobModule(injector: Injector): BackgroundJobModule {
  const apollo = () => injector.get(Apollo);

  return {
    documents: {
      jobState: GQL_JOB_STATE,
      jobHistory: GQL_JOB_HISTORY,
    },
    async loadJobStates(options = {}) {
      const filter = options.jobName ? { jobName: { eq: options.jobName } } : undefined;
      const res = await firstValueFrom(
        apollo().query({
          query: GQL_JOB_STATE,
          variables: {
            skip: options.skip ?? 0,
            take: options.take ?? 20,
            filter,
          },
          fetchPolicy: "no-cache",
          errorPolicy: "none",
        }),
      );
      return requireListPage(res.data?.jobState);
    },
    async loadJobHistory(variables) {
      const res = await firstValueFrom(apollo().query({
        query: GQL_JOB_HISTORY,
        variables,
        fetchPolicy: "no-cache",
        errorPolicy: "none",
      }));
      const job = res.data?.jobState?.items?.[0];
      return requireListPage(job?.id === variables.id ? job.executionHistories : null);
    },
    init: async () => undefined,
  };
}
