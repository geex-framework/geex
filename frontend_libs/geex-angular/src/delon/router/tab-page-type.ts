import { signal, WritableSignal } from "@angular/core";
import type { ActivatedRouteSnapshot } from "@angular/router";

export const pageTypeIcons = {
  list: "unordered-list",
  create: "plus",
  detail: "file-text",
  edit: "edit",
} as const;

export type TabPageType = keyof typeof pageTypeIcons;

// A detached tab retains its own snapshot. Closing it also releases its page type.
const types = new WeakMap<ActivatedRouteSnapshot, WritableSignal<TabPageType | undefined>>();

export function tabPageType(route: ActivatedRouteSnapshot) {
  let type = types.get(route);
  if (!type) {
    type = signal<TabPageType | undefined>(undefined);
    types.set(route, type);
  }
  return type;
}
