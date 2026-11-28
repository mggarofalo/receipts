import { beforeEach, describe, expect, it, vi } from "vitest";
import { createElement, type ReactNode } from "react";
import { renderHook, waitFor } from "@testing-library/react";
import { QueryClientProvider } from "@tanstack/react-query";
import { createQueryClient, createQueryWrapper } from "@/test/test-utils";
import { client } from "@/lib/api-client";
import { queryKeys } from "@/lib/query-invalidation";
import {
  fetchCurrentTaxonomy,
  useCategoryTaxonomy,
  useRefetchCurrentTaxonomy,
  useTaxonomyRevision,
} from "./useCategoryTaxonomy";

vi.mock("@/lib/api-client", () => ({ client: { GET: vi.fn() } }));

beforeEach(() => vi.clearAllMocks());

describe("useCategoryTaxonomy", () => {
  it("fetches the complete revision without a provider or pagination", async () => {
    const revision = {
      id: "revision",
      nodes: [{ id: "archive", name: "Archive", archived: true }],
    };
    vi.mocked(client.GET).mockResolvedValue({ data: revision } as never);
    const { result } = renderHook(() => useCategoryTaxonomy(), {
      wrapper: createQueryWrapper(),
    });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(revision);
    expect(client.GET).toHaveBeenCalledWith(
      "/api/taxonomy",
      expect.objectContaining({ signal: expect.any(AbortSignal) }),
    );
    expect(client.GET).toHaveBeenCalledTimes(1);
  });

  it("surfaces failures locally and supports an explicit retry", async () => {
    const error = { detail: "Taxonomy unavailable" };
    vi.mocked(client.GET)
      .mockResolvedValueOnce({ error } as never)
      .mockResolvedValueOnce({ data: { id: "recovered", nodes: [] } } as never);
    const { result } = renderHook(() => useCategoryTaxonomy(), {
      wrapper: createQueryWrapper(),
    });
    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toEqual(error);
    await result.current.refetch();
    await waitFor(() => expect(result.current.data?.id).toBe("recovered"));
  });

  it("does not fetch while disabled", () => {
    renderHook(() => useCategoryTaxonomy(false), {
      wrapper: createQueryWrapper(),
    });
    expect(client.GET).not.toHaveBeenCalled();
  });
});

describe("fetchCurrentTaxonomy", () => {
  it("rejects with the problem rather than resolving empty", async () => {
    const error = { status: 503, detail: "Unavailable" };
    vi.mocked(client.GET).mockResolvedValue({ error } as never);
    await expect(fetchCurrentTaxonomy()).rejects.toBe(error);
  });
});

describe("useTaxonomyRevision", () => {
  it("reads a recorded revision under its own key", async () => {
    const cache = createQueryClient();
    const wrapper = ({ children }: { children: ReactNode }) =>
      createElement(QueryClientProvider, { client: cache }, children);
    const revision = { id: "old", nodes: [] };
    vi.mocked(client.GET).mockResolvedValue({ data: revision } as never);
    const { result } = renderHook(() => useTaxonomyRevision("old"), {
      wrapper,
    });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(client.GET).toHaveBeenCalledWith(
      "/api/taxonomy/revisions/{id}",
      expect.objectContaining({ params: { path: { id: "old" } } }),
    );
    expect(cache.getQueryData(queryKeys.taxonomyRevision("old"))).toEqual(
      revision,
    );
    expect(cache.getQueryData(queryKeys.taxonomyCurrent)).toBeUndefined();
  });

  it("reads the current revision when no revision is chosen", async () => {
    vi.mocked(client.GET).mockResolvedValue({
      data: { id: "now", nodes: [] },
    } as never);
    const { result } = renderHook(() => useTaxonomyRevision(null), {
      wrapper: createQueryWrapper(),
    });
    await waitFor(() => expect(result.current.data?.id).toBe("now"));
    expect(client.GET).toHaveBeenCalledWith(
      "/api/taxonomy",
      expect.objectContaining({ signal: expect.any(AbortSignal) }),
    );
  });
});

describe("useRefetchCurrentTaxonomy", () => {
  it("bypasses fresh cached data and stores the latest revision", async () => {
    const cache = createQueryClient();
    cache.setQueryData(queryKeys.taxonomyCurrent, { id: "cached", nodes: [] });
    const wrapper = ({ children }: { children: ReactNode }) =>
      createElement(QueryClientProvider, { client: cache }, children);
    vi.mocked(client.GET).mockResolvedValue({
      data: { id: "latest", nodes: [] },
    } as never);
    const { result } = renderHook(() => useRefetchCurrentTaxonomy(), {
      wrapper,
    });
    await expect(result.current()).resolves.toEqual({
      id: "latest",
      nodes: [],
    });
    expect(cache.getQueryData(queryKeys.taxonomyCurrent)).toEqual({
      id: "latest",
      nodes: [],
    });
  });

  it("returns the same function across renders", () => {
    const { result, rerender } = renderHook(() => useRefetchCurrentTaxonomy(), {
      wrapper: createQueryWrapper(),
    });
    const first = result.current;
    rerender();
    expect(result.current).toBe(first);
  });
});
