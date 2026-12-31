import type { FormGroup } from "@angular/forms";
import { cloneDeep, isEqual } from "lodash-es";
import type { GeexTypedFormGroup } from "../delon/types";

/** Compare only editable fields, after converting widget values to their API representation. */
export function changedFields<T extends object>(original: Partial<T>, current: T): Partial<T> {
  const changes: Partial<T> = {};
  for (const key of Object.keys(current) as Array<keyof T>) {
    if (current[key] !== undefined && !isEqual(original[key], current[key])) {
      changes[key] = current[key];
    }
  }
  return changes;
}

const baselines = new WeakMap<FormGroup, object>();

/** Native groups need pristine state too, but only fb.build() exposes getChanges(). */
export function acceptForm(form: FormGroup): void {
  if (baselines.has(form)) baselines.set(form, cloneDeep(form.value));
  form.markAsPristine();
}

export function withChanges<TValue>(form: FormGroup): GeexTypedFormGroup<TValue> {
  baselines.set(form, cloneDeep(form.value));
  return Object.assign(form, {
    getChanges(project?: (value: TValue) => object) {
      const original = baselines.get(form)!;
      return project
        ? changedFields(project(cloneDeep(original) as TValue), project(form.value))
        : changedFields(original, form.value);
    },
  }) as GeexTypedFormGroup<TValue>;
}
