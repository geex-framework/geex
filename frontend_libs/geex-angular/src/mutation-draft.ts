import type { GeexMutation } from "./mutation";

// Page bindings own draft boundaries. Business actions cannot clear an uncertain result.
const onReset = new WeakMap<GeexMutation, () => void>();

export function bindMutationDraft(mutation: GeexMutation, reset: () => void): void {
  onReset.set(mutation, reset);
}

export function resetMutationDraft(mutation: GeexMutation): void {
  onReset.get(mutation)?.();
}
