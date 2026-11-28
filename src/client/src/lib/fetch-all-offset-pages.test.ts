import {
  ALL_PAGES_PAGE_SIZE,
  fetchAllOffsetPages,
  type OffsetPageRequest,
} from "./fetch-all-offset-pages";

function rows(count: number, start = 0) {
  return Array.from({ length: count }, (_, i) => ({ id: start + i }));
}

/** A well-behaved server holding `total` rows. */
function server(total: number) {
  return vi.fn(async ({ offset, limit }: OffsetPageRequest) => ({
    data: rows(Math.max(0, Math.min(limit, total - offset)), offset),
    total,
  }));
}

describe("fetchAllOffsetPages", () => {
  it("reads every page in order at the default page size", async () => {
    const fetchPage = server(1_100);

    const result = await fetchAllOffsetPages(fetchPage);

    expect(result.total).toBe(1_100);
    expect(result.items.map((r) => r.id)).toEqual(rows(1_100).map((r) => r.id));
    expect(fetchPage.mock.calls.map(([req]) => req.offset)).toEqual([
      0, 500, 1_000,
    ]);
    expect(fetchPage.mock.calls[0][0].limit).toBe(ALL_PAGES_PAGE_SIZE);
  });

  it("stops after an exactly full last page once the total is read", async () => {
    const fetchPage = server(1_000);

    const result = await fetchAllOffsetPages(fetchPage);

    expect(result.items).toHaveLength(1_000);
    expect(fetchPage).toHaveBeenCalledTimes(2);
  });

  it("honours a custom page size", async () => {
    const fetchPage = server(5);

    const result = await fetchAllOffsetPages(fetchPage, { pageSize: 2 });

    expect(result.items).toHaveLength(5);
    expect(fetchPage.mock.calls.map(([req]) => [req.offset, req.limit])).toEqual(
      [
        [0, 2],
        [2, 2],
        [4, 2],
      ],
    );
  });

  it("returns nothing for an empty list after one request", async () => {
    const fetchPage = vi.fn(async () => ({ data: [], total: 0 }));

    const result = await fetchAllOffsetPages(fetchPage);

    expect(result).toEqual({ items: [], total: 0 });
    expect(fetchPage).toHaveBeenCalledTimes(1);
  });

  it("treats a missing body as an empty list", async () => {
    const fetchPage = vi.fn(async () => undefined);

    const result = await fetchAllOffsetPages(fetchPage);

    expect(result).toEqual({ items: [], total: 0 });
  });

  it("stops on a short page even if the total claims more", async () => {
    const fetchPage = vi.fn(async ({ offset }: OffsetPageRequest) => ({
      data: offset === 0 ? rows(3) : rows(500),
      total: 9_999,
    }));

    const result = await fetchAllOffsetPages(fetchPage);

    expect(result.items).toHaveLength(3);
    expect(fetchPage).toHaveBeenCalledTimes(1);
  });

  it("passes the signal to every page request", async () => {
    const controller = new AbortController();
    const fetchPage = server(600);

    await fetchAllOffsetPages(fetchPage, { signal: controller.signal });

    expect(fetchPage).toHaveBeenCalledTimes(2);
    for (const [req] of fetchPage.mock.calls) {
      expect(req.signal).toBe(controller.signal);
    }
  });

  it("stops before the next page once the signal aborts", async () => {
    const controller = new AbortController();
    const fetchPage = vi.fn(async ({ offset }: OffsetPageRequest) => {
      controller.abort();
      return { data: rows(500, offset), total: 1_500 };
    });

    await expect(
      fetchAllOffsetPages(fetchPage, { signal: controller.signal }),
    ).rejects.toMatchObject({ name: "AbortError" });
    expect(fetchPage).toHaveBeenCalledTimes(1);
  });

  it("propagates a page failure unchanged", async () => {
    const failure = { status: 500, detail: "boom" };
    const fetchPage = vi
      .fn()
      .mockResolvedValueOnce({ data: rows(500), total: 600 })
      .mockRejectedValueOnce(failure);

    await expect(fetchAllOffsetPages(fetchPage)).rejects.toBe(failure);
  });

  it("throws when the total changes mid-load and a stable total is required", async () => {
    const fetchPage = vi
      .fn()
      .mockResolvedValueOnce({ data: rows(500), total: 600 })
      .mockResolvedValueOnce({ data: rows(101, 500), total: 601 });

    await expect(
      fetchAllOffsetPages(fetchPage, { totalChangedMessage: "list changed" }),
    ).rejects.toThrow("list changed");
  });

  it("keeps the first total when a changed total is tolerated", async () => {
    const fetchPage = vi
      .fn()
      .mockResolvedValueOnce({ data: rows(500), total: 600 })
      .mockResolvedValueOnce({ data: rows(100, 500), total: 601 });

    const result = await fetchAllOffsetPages(fetchPage);

    expect(result.items).toHaveLength(600);
    expect(result.total).toBe(600);
  });

  it("accepts a string total from int64 fields", async () => {
    const fetchPage = vi.fn(async () => ({ data: rows(2), total: "2" }));

    const result = await fetchAllOffsetPages(fetchPage);

    expect(result.total).toBe(2);
  });
});
