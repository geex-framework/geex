import type { TypedFormGroup } from "@angular/forms";

/** Loose entity / DTO shape used by page bases (host `Hint<T>`-compatible). */
export type GeexHint<T> = T & Record<string, any>;

export interface GeexTypedFormGroup<TValue> extends TypedFormGroup<TValue> {
  getChanges(): Partial<TValue>;
  /** Normalize both values using the same editable fields and API conversion. */
  getChanges<TResult extends object>(project: (value: TValue) => TResult): Partial<TResult>;
}
