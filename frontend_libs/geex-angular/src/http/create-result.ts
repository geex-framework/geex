import { HttpContext, HttpContextToken } from "@angular/common/http";
import { getOperationAST, type DocumentNode } from "graphql";

// Interceptors run before the mutation can discard a late reply.
export const CURRENT_CREATE_DRAFT = new HttpContextToken<(() => boolean) | undefined>(() => undefined);

// Match the actual root field, independent of the operation name, alias or variable name.
export function ordinaryCreate(document: DocumentNode, context?: Record<string, unknown>): boolean {
  if (context?.geexReconciledCreate === true) return false;
  const operation = getOperationAST(document);
  if (operation?.operation !== "mutation" || operation.selectionSet.selections.length !== 1) return false;
  const [field] = operation.selectionSet.selections;
  if (field?.kind !== "Field" || !/^create(?:[A-Z_]|$)/.test(field.name.value)) return false;
  return !field.arguments?.some(arg => arg.name.value === "id");
}

/** For operations that reconcile the original request themselves, including after a lost receipt. */
export const RECONCILED_CREATE = { geexReconciledCreate: true } as const;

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
