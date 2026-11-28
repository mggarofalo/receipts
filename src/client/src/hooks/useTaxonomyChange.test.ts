import { createElement, type ReactNode } from "react";
import { act, renderHook, waitFor } from "@testing-library/react";
import {
  QueryClient,
  QueryClientProvider,
  useQuery,
} from "@tanstack/react-query";
import type { components } from "@/generated/api";
import mockClient, { resetMockClient } from "@/test/mock-api-client";
import { queryKeys } from "@/lib/query-invalidation";
import { useTaxonomyChange } from "./useTaxonomyChange";

vi.mock("@/lib/api-client", () => ({ default: mockClient }));

type Revision = components["schemas"]["TaxonomyRevisionResponse"];
type Request = components["schemas"]["TaxonomyChangeRequest"];

const saved: Revision = {
  id: "rev-2",
  sequence: 3,
  previousRevisionId: "rev-1",
  recordedAt: "2026-11-27T12:00:00Z",
  actor: "admin",
  reason: "Add a category",
  operationId: "op-1",
  affectedCount: 1,
  nodes: [{ id: "food", name: "Food", archived: false }],
};
const body: Request = {
  expectedRevisionId: "rev-1",
  operationId: "op-1",
  reason: "Add a category",
  changes: [
    { kind: "create", categoryId: "food", name: "Food", parentId: null },
  ],
};

let cache: QueryClient;
function wrapper({ children }: { children: ReactNode }) {
  return createElement(QueryClientProvider, { client: cache }, children);
}

// Every projection the shared taxonomy domain policy owns.
const taxonomyProjections = [
  queryKeys.taxonomyCurrent,
  queryKeys.categoryCurrentHierarchy,
  queryKeys.categoryTrendsCurrentHierarchy,
];

function seedProjections() {
  for (const key of taxonomyProjections)
    cache.setQueryData(key, { seeded: true });
  cache.setQueryData(
    ["reports", "category-trends", { categoryView: "asClassified" }],
    {},
  );
}

function resolveSaved() {
  mockClient.POST.mockResolvedValue({
    data: saved,
    error: undefined,
    response: new Response(null, { status: 200 }),
  });
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((r) => {
    resolve = r;
  });
  return { promise, resolve };
}

beforeEach(() => {
  resetMockClient();
  // Seeded projections have no observers; keep them so their state is inspectable.
  cache = new QueryClient({
    defaultOptions: {
      queries: { retry: false, gcTime: Infinity },
      mutations: { retry: false },
    },
  });
});

describe("useTaxonomyChange", () => {
  it("posts the change, publishes the saved revision and runs the full taxonomy policy", async () => {
    mockClient.POST.mockResolvedValue({
      data: saved,
      error: undefined,
      response: new Response(null, { status: 200 }),
    });
    seedProjections();
    const onSuccess = vi.fn();
    const { result } = renderHook(() => useTaxonomyChange({ onSuccess }), {
      wrapper,
    });

    await act(() => result.current.mutateAsync(body));

    expect(mockClient.POST).toHaveBeenCalledWith(
      "/api/taxonomy/changes",
      expect.objectContaining({ body }),
    );
    expect(cache.getQueryData(queryKeys.taxonomyCurrent)).toEqual(saved);
    expect(onSuccess).toHaveBeenCalledWith(saved, body);
    expect(
      cache.getQueryState(queryKeys.categoryCurrentHierarchy)?.isInvalidated,
    ).toBe(true);
    expect(
      cache.getQueryState(queryKeys.categoryTrendsCurrentHierarchy)
        ?.isInvalidated,
    ).toBe(true);
    expect(
      cache.getQueryState([
        "reports",
        "category-trends",
        { categoryView: "asClassified" },
      ])?.isInvalidated,
    ).toBe(false);
  });

  it("cancels an in-flight current-tree read before publishing the saved revision", async () => {
    let signal: AbortSignal | undefined;
    void cache
      .fetchQuery({
        queryKey: queryKeys.taxonomyCurrent,
        queryFn: ({ signal: s }) => {
          signal = s;
          return new Promise(() => {});
        },
      })
      .catch(() => {});
    mockClient.POST.mockResolvedValue({
      data: saved,
      error: undefined,
      response: new Response(null, { status: 200 }),
    });
    const { result } = renderHook(() => useTaxonomyChange(), { wrapper });

    await act(() => result.current.mutateAsync(body));

    expect(signal?.aborted).toBe(true);
    expect(cache.getQueryData(queryKeys.taxonomyCurrent)).toEqual(saved);
  });

  it("hands the normalised problem to the caller with its status and detail, and still repairs projections", async () => {
    const problem = { status: 409, detail: "The tree changed." };
    mockClient.POST.mockResolvedValue({
      data: undefined,
      error: problem,
      response: new Response(null, { status: 409 }),
    });
    seedProjections();
    const onError = vi.fn();
    const { result } = renderHook(() => useTaxonomyChange({ onError }), {
      wrapper,
    });

    await act(async () => {
      await expect(result.current.mutateAsync(body)).rejects.toBe(problem);
    });

    expect(onError).toHaveBeenCalledWith(problem);
    await waitFor(() => expect(result.current.error).toBe(problem));
    expect(result.current.error).toMatchObject({
      status: 409,
      detail: "The tree changed.",
    });
    for (const key of taxonomyProjections)
      expect(cache.getQueryState(key)?.isInvalidated).toBe(true);
  });
  it("cancels an in-flight read of an inactive dependent projection so its stale result never lands", async () => {
    // Arrange: an unobserved trends read is still loading the pre-change tree.
    const expected = { seeded: true };
    cache.setQueryData(queryKeys.categoryTrendsCurrentHierarchy, expected);
    const staleRead = deferred<{ stale: true }>();
    let signal: AbortSignal | undefined;
    void cache
      .fetchQuery({
        queryKey: queryKeys.categoryTrendsCurrentHierarchy,
        queryFn: ({ signal: s }) => {
          signal = s;
          return staleRead.promise;
        },
        staleTime: 0,
      })
      .catch(() => {});
    expect(
      cache.getQueryState(queryKeys.categoryTrendsCurrentHierarchy)
        ?.fetchStatus,
    ).toBe("fetching");
    resolveSaved();
    const { result } = renderHook(() => useTaxonomyChange(), { wrapper });

    // Act: commit the change, then let the stale read finish afterwards.
    await act(() => result.current.mutateAsync(body));
    await act(async () => {
      staleRead.resolve({ stale: true });
      await staleRead.promise;
    });

    // Assert: the read was aborted and its old result did not clear staleness.
    const actual = cache.getQueryState(
      queryKeys.categoryTrendsCurrentHierarchy,
    );
    expect(signal?.aborted).toBe(true);
    expect(actual?.data).toEqual(expected);
    expect(actual?.isInvalidated).toBe(true);
    expect(actual?.fetchStatus).toBe("idle");
  });

  it("runs the caller's onSuccess only after the active projections have refetched", async () => {
    // Arrange: a mounted hierarchy query whose post-change refetch we control.
    const expected = { fresh: true };
    const refetch = deferred<typeof expected>();
    const queryFn = vi
      .fn()
      .mockResolvedValueOnce({ initial: true })
      .mockReturnValueOnce(refetch.promise);
    const seenAtSuccess: unknown[] = [];
    const onSuccess = vi.fn(() => {
      seenAtSuccess.push(
        cache.getQueryData(queryKeys.categoryCurrentHierarchy),
      );
    });
    resolveSaved();
    const { result } = renderHook(
      () => {
        useQuery({
          queryKey: queryKeys.categoryCurrentHierarchy,
          queryFn,
          staleTime: Infinity,
        });
        return useTaxonomyChange({ onSuccess });
      },
      { wrapper },
    );
    await waitFor(() =>
      expect(cache.getQueryData(queryKeys.categoryCurrentHierarchy)).toEqual({
        initial: true,
      }),
    );

    // Act: start the change; the repair's refetch is pending.
    let mutation!: Promise<unknown>;
    act(() => {
      mutation = result.current.mutateAsync(body);
    });
    await waitFor(() => expect(queryFn).toHaveBeenCalledTimes(2));

    // Assert: the caller is not told about success while the repair runs.
    expect(onSuccess).not.toHaveBeenCalled();

    await act(async () => {
      refetch.resolve(expected);
      await mutation;
    });

    expect(onSuccess).toHaveBeenCalledTimes(1);
    expect(seenAtSuccess).toEqual([expected]);
  });

  it("leaves the taxonomy projections untouched when the change is rejected with a non-409 status", async () => {
    // Arrange
    const problem = { status: 400, detail: "Name is required." };
    mockClient.POST.mockResolvedValue({
      data: undefined,
      error: problem,
      response: new Response(null, { status: 400 }),
    });
    seedProjections();
    const onError = vi.fn();
    const { result } = renderHook(() => useTaxonomyChange({ onError }), {
      wrapper,
    });

    // Act
    await act(async () => {
      await expect(result.current.mutateAsync(body)).rejects.toBe(problem);
      // Give a fire-and-forget repair, were one started, time to run.
      await new Promise((r) => setTimeout(r, 0));
    });

    // Assert
    expect(onError).toHaveBeenCalledWith(problem);
    for (const key of taxonomyProjections) {
      const actual = cache.getQueryState(key);
      expect(actual?.isInvalidated).toBe(false);
      expect(actual?.data).toEqual({ seeded: true });
    }
  });
});
