import { Injector } from "@angular/core";
import { Apollo } from "apollo-angular";
import { requireListPage } from "@geexcode/geex-angular";
import { firstValueFrom } from "rxjs";
import { GQL_AUDIT_LOGS, GQL_DELETE_AUDIT_LOGS } from "./graphql";
import type { AuditLogsModule } from "./audit-logs.types";

export function createAuditLogsModule(injector: Injector): AuditLogsModule {
  const apollo = () => injector.get(Apollo);

  return {
    documents: {
      auditLogs: GQL_AUDIT_LOGS,
      deleteAuditLogs: GQL_DELETE_AUDIT_LOGS,
    },
    async loadAuditLogs(options = {}) {
      const traceId = options.traceId?.trim();
      const res = await firstValueFrom(
        apollo().query({
          query: GQL_AUDIT_LOGS,
          variables: {
            skip: options.skip ?? 0,
            take: options.take ?? 20,
            filter: traceId ? { traceId: { eq: traceId } } : undefined,
          },
          fetchPolicy: "no-cache",
          errorPolicy: "none",
        }),
      );
      return requireListPage(res.data?.auditLogs);
    },
    async deleteAuditLogs(ids: string[]) {
      const res = await firstValueFrom(
        apollo().mutate({
          mutation: GQL_DELETE_AUDIT_LOGS,
          errorPolicy: "none",
          variables: { ids },
        }),
      );
      return res.data?.deleteAuditLogs ?? 0;
    },
    init: async () => undefined,
  };
}
