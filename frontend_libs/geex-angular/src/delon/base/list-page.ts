/** The collection segment returned by an offset-paginated query. */
export interface GeexListPage<T> {
  items?: readonly (T | null)[] | null;
  totalCount?: number | null;
}

export class IncompleteListPageError extends Error {}

/** Validate the entire response before using its count for navigation or batch selection. */
export function requireListPage<T extends GeexListPage<unknown>>(page: T | null | undefined) {
  if (!Array.isArray(page?.items) || page.totalCount == null ||
      !Number.isSafeInteger(page.totalCount) || page.totalCount < 0)
    throw new IncompleteListPageError("Incomplete list page.");
  return page as T & { items: NonNullable<T["items"]>; totalCount: number };
}
