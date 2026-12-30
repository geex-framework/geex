import { HttpContext, HttpContextToken } from "@angular/common/http";

// Only the creation workflow can tell the operator how to verify an absent receipt.
export const VERIFY_CREATE_RESULT = new HttpContextToken<boolean>(() => false);

export function createResultContext() {
  return { httpContext: new HttpContext().set(VERIFY_CREATE_RESULT, true) };
}
