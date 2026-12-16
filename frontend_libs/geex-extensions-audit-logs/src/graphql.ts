import type { TypedDocumentNode } from "apollo-angular";
import gql from "graphql-tag";
import type { AuditLogItem } from "./audit-logs.types";

export const GQL_AUDIT_LOGS: TypedDocumentNode<{ auditLogs: { items: AuditLogItem[]; totalCount: number } }, {
  skip: number;
  take: number;
  filter?: { traceId: { eq: string } };
}> = gql`
  query auditLogs($skip: Int, $take: Int, $filter: AuditLogFilterInput) {
    auditLogs(skip: $skip, take: $take, filter: $filter) {
      totalCount
      items {
        id
        operationName
        operationType
        isSuccess
        operatorId
        traceId
        clientIp
        createdOn
      }
    }
  }
`;

export const GQL_DELETE_AUDIT_LOGS: TypedDocumentNode<{ deleteAuditLogs: number }, { ids: string[] }> = gql`
  mutation deleteAuditLogs($ids: [String!]!) {
    deleteAuditLogs(request: { ids: $ids })
  }
`;
