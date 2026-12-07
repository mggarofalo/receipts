import {
  fetchAllOffsetPages,
  type OffsetPage,
  type OffsetPageRequest,
} from "@/lib/fetch-all-offset-pages";

export const TRASH_CHANGED_MESSAGE =
  "The trash changed while it was loading. Reload to see the current list.";

/**
 * Reads every page of a `GET /api/{entity}/deleted` list. The Recycle Bin must list
 * everything Empty Trash can purge, so a first page is never enough, and a read
 * that sees the trash change between pages fails rather than skip or repeat a row.
 */
export async function fetchAllTrashed<TItem>(
  fetchPage: (
    request: OffsetPageRequest,
  ) => Promise<OffsetPage<TItem> | undefined>,
  signal?: AbortSignal,
): Promise<TItem[]> {
  const { items } = await fetchAllOffsetPages(fetchPage, {
    signal,
    totalChangedMessage: TRASH_CHANGED_MESSAGE,
  });
  return items;
}
