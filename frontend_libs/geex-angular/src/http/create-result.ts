import { HttpContext, HttpContextToken } from "@angular/common/http";
import type { OperationVariables } from "@apollo/client";
import { getOperationAST, type DocumentNode } from "graphql";

// Interceptors run before the mutation can discard a late reply.
export const CURRENT_CREATE_DRAFT = new HttpContextToken<(() => boolean) | undefined>(() => undefined);

// Match the actual root field, independent of the operation name, alias or variable name.
export function ordinaryCreate(document: DocumentNode, variables: OperationVariables): boolean {
  const operation = getOperationAST(document);
  if (operation?.operation !== "mutation" || operation.selectionSet.selections.length !== 1) return false;
  const [field] = operation.selectionSet.selections;
  if (field?.kind !== "Field" || !/^create(?:[A-Z_]|$)/.test(field.name.value)) return false;
  // A write on an existing aggregate and a numbered request have their own reconciliation.
  if (field.arguments?.some(arg => arg.name.value === "id")) return false;
  const request = field.arguments?.find(arg => arg.name.value === "request")?.value;
  if (request?.kind !== "Variable") return true;
  const input = variables[request.name.value] as Record<string, unknown> | undefined;
  const numbered = [input?.requestNo, input?.refundRequestNo].some(value => typeof value === "string" && value.trim());
  return !numbered && !(input?.associatedEntityId && typeof input.associatedEntityRevision === "string");
}

export class MutationRequest {
  private readonly current: () => boolean;
  private httpContext?: HttpContext;

  constructor(current: () => boolean) {
    this.current = current;
  }

  get creating(): boolean {
    return this.httpContext !== undefined;
  }

  forCreate(): { httpContext: HttpContext } {
    this.httpContext ??= new HttpContext().set(CURRENT_CREATE_DRAFT, this.current);
    return { httpContext: this.httpContext };
  }
}
