import type { TypedDocumentNode } from "apollo-angular";
import gql from "graphql-tag";
import type { JobStateItem } from "./background-job.types";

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
        executionHistories {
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
