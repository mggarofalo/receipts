/** Page size for "load the whole list" reads (the API's list maximum). */
export const ALL_PAGES_PAGE_SIZE = 500;

/** One page of an offset/limit list endpoint, as the generated client returns it. */
export interface OffsetPage<TItem> {
  data?: TItem[] | null;
  total?: number | string | null;
}

export interface OffsetPageRequest {
  offset: number;
  limit: number;
  signal?: AbortSignal;
}

export interface FetchAllOffsetPagesOptions {
  /** Rows requested per page. Defaults to {@link ALL_PAGES_PAGE_SIZE}. */
  pageSize?: number;
  /** Passed to every page request; an aborted signal stops before the next page. */
  signal?: AbortSignal;
  /**
   * Fail instead of stitching pages from two versions of the list. When set, a page
   * whose `total` differs from the first page's throws an Error with this message.
   */
  totalChangedMessage?: string;
}

export interface AllOffsetPages<TItem> {
  items: TItem[];
  /** The `total` the server reported (0 when it reported none). */
  total: number;
}

/**
 * Reads every page of an offset/limit list endpoint in order and concatenates the
 * rows. Stops when a page comes back short or the reported total has been read.
 * `fetchPage` should throw on a failed request; its error propagates unchanged.
 */
export async function fetchAllOffsetPages<TItem>(
  fetchPage: (
    request: OffsetPageRequest,
  ) => Promise<OffsetPage<TItem> | undefined>,
  options: FetchAllOffsetPagesOptions = {},
): Promise<AllOffsetPages<TItem>> {
  const {
    pageSize = ALL_PAGES_PAGE_SIZE,
    signal,
    totalChangedMessage,
  } = options;
  const items: TItem[] = [];
  let expectedTotal: number | undefined;

  for (;;) {
    signal?.throwIfAborted();
    const page = await fetchPage({
      offset: items.length,
      limit: pageSize,
      signal,
    });
    const pageTotal = Number(page?.total ?? 0);
    if (
      totalChangedMessage !== undefined &&
      expectedTotal !== undefined &&
      pageTotal !== expectedTotal
    ) {
      throw new Error(totalChangedMessage);
    }
    expectedTotal ??= pageTotal;
    const rows = page?.data ?? [];
    items.push(...rows);
    if (rows.length < pageSize || items.length >= expectedTotal) break;
  }

  return { items, total: expectedTotal };
}
