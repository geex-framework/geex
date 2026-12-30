import { HttpContext, HttpContextToken } from "@angular/common/http";

// Interceptors run before the mutation can discard a late reply.
export const CURRENT_CREATE_DRAFT = new HttpContextToken<(() => boolean) | undefined>(() => undefined);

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
