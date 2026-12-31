import type { TypedDocumentNode } from "apollo-angular";
import gql from "graphql-tag";
import type { JobHistoryPage, JobHistoryVariables, JobStateItem } from "./background-job.types";

type JobStateVariables = { skip: number; take: number; filter?: { jobName: { eq: string } } };

export const GQL_JOB_STATE: TypedDocumentNode<{ jobState: { items: JobStateItem[]; totalCount: number } }, JobStateVariables> = gql`
  query jobState($skip: Int, $take: Int, $filter: JobStateFilterInput) {
    jobState(skip: $skip, take: $take, filter: $filter) {
      totalCount
      items {
        id
        jobName
        cron
        lastExecutionTime
        nextExecutionTime
      }
    }
  }
`;

export const GQL_JOB_HISTORY: TypedDocumentNode<{
  jobState: { items: { id: string; executionHistories: JobHistoryPage | null }[] };
}, JobHistoryVariables> = gql`
  query jobHistory($id: String!, $skip: Int!, $take: Int!) {
    jobState(filter: { id: { eq: $id } }, skip: 0, take: 1) {
      items {
        id
        executionHistories(skip: $skip, take: $take) {
          totalCount
          items {
            id
            jobName
            isSuccess
            executionStartTime
            executionEndTime
            message
          }
        }
      }
    }
  }
`;
