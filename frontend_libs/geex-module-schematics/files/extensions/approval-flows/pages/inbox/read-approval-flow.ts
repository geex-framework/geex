import type { Apollo } from "apollo-angular";

import { approvalFlowById } from "../../graphql/operations.gql";

export async function readApprovalFlow(apollo: Apollo, id: string) {
  const result = await apollo.query({
    // A save can finish while an earlier change check for this ID is still in flight.
    context: { queryDeduplication: false },
    query: approvalFlowById, variables: { id }, fetchPolicy: "no-cache", errorPolicy: "none",
  }).firstValuePromise();
  if (result.error) throw result.error;
  const flow = result.data?.approvalFlowById;
  if (flow === undefined || (flow !== null && (flow.id !== id || typeof flow.revision !== "string"))) {
    throw new Error("Unexpected approval flow detail");
  }
  return flow;
}
