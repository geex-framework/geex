import type { GeexMutation } from "./mutation";

// Page bindings own draft boundaries. Business actions cannot clear an uncertain result.
const drafts = new WeakMap<GeexMutation, { reset(): void; review(): Promise<void> | undefined }>();
const editors = new WeakMap<object, GeexMutation>();

export function bindMutationDraft(mutation: GeexMutation, reset: () => void, review: () => Promise<void> | undefined): void {
  drafts.set(mutation, { reset, review });
}

export function resetMutationDraft(mutation: GeexMutation): void {
  drafts.get(mutation)?.reset();
}

export function bindMutationLayout(layout: object, mutation: GeexMutation): () => void {
  editors.set(layout, mutation);
  return () => editors.delete(layout);
}

export function reviewMutationLayout(layout: object): Promise<void> | undefined {
  const mutation = editors.get(layout);
  return mutation && drafts.get(mutation)?.review();
}
