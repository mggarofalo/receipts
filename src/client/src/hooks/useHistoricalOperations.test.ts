import { createElement, type ReactNode } from "react";
import { act, renderHook, waitFor } from "@testing-library/react";
import { onlineManager, QueryClientProvider } from "@tanstack/react-query";
import { createQueryClient } from "@/test/test-utils";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import { queryKeys } from "@/lib/query-invalidation";
import {
  FIRST_LOAD_RECOVERY_ATTEMPTS,
  FIRST_LOAD_RECOVERY_POLL_MS,
} from "@/lib/first-load-recovery";
import type { components } from "@/generated/api";
import {
  useApplyHistoricalOperation,
  useAutomaticClassificationActivity,
  useHistoricalGroups,
  useHistoricalOperation,
  useHistoricalOperationItems,
  useSetHistoricalDisposition,
  useUndoHistoricalOperation,
} from "./useHistoricalOperations";

vi.mock("@/lib/api-client", () => ({ client: mockClient }));

type HistoricalOperationState =
  components["schemas"]["HistoricalOperationState"];

let cache: ReturnType<typeof createQueryClient>;
function wrapper({ children }: { children: ReactNode }) {
  return createElement(QueryClientProvider, { client: cache }, children);
}

beforeEach(() => {
  resetMockClient();
  cache = createQueryClient();
});

afterEach(() => {
  onlineManager.setOnline(true);
});

describe("useHistoricalGroups", () => {
  it("maps the state filter to its query flag under the page key", async () => {
    const page = { items: [], total: 0 };
    mockClient.GET.mockResolvedValue({ data: page, error: undefined });
    const filters = {
      offset: 25,
      q: "milk",
      state: "Conflict",
      disposition: "visible" as const,
      sort: "mostPurchases" as const,
    };
    const { result } = renderHook(() => useHistoricalGroups(filters), {
      wrapper,
    });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/historical-reclassifications/groups",
      expect.objectContaining({
        signal: expect.any(AbortSignal),
        params: {
          query: expect.objectContaining({
            offset: 25,
            limit: 25,
            q: "milk",
            conflictsOnly: true,
            unassignedOnly: undefined,
            dispositionFilter: "visible",
          }),
        },
      }),
    );
    expect(
      cache.getQueryData(
        queryKeys.historicalGroupPage(
          25,
          "milk",
          "Conflict",
          "visible",
          "mostPurchases",
        ),
      ),
    ).toEqual(page);
  });

  it("reports a failure without retrying", async () => {
    const problem = { status: 503, detail: "Unavailable" };
    mockClient.GET.mockResolvedValue({ data: undefined, error: problem });
    const { result } = renderHook(
      () =>
        useHistoricalGroups({
          offset: 0,
          q: "",
          state: "All",
          disposition: "visible",
          sort: "mostPurchases",
        }),
      { wrapper },
    );
    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toBe(problem);
    expect(mockClient.GET).toHaveBeenCalledTimes(1);
  });
});

describe("operation-scoped reads", () => {
  it("does not read items until an operation is chosen", () => {
    renderHook(() => useHistoricalOperationItems(null, 0), { wrapper });
    expect(mockClient.GET).not.toHaveBeenCalled();
  });

  it("polls automatic activity only while open", () => {
    renderHook(() => useAutomaticClassificationActivity("user", 0, false), {
      wrapper,
    });
    expect(mockClient.GET).not.toHaveBeenCalled();
  });
});

describe("historical writes", () => {
  it("throws the problem so the caller's inline error shows it", async () => {
    const problem = { status: 409, detail: "Changed elsewhere" };
    mockClient.PUT.mockResolvedValue({ data: undefined, error: problem });
    const { result } = renderHook(() => useSetHistoricalDisposition(), {
      wrapper,
    });
    await expect(
      result.current.mutateAsync({
        group: { store: "S", rawDescription: "Milk", itemCode: null },
        disposition: "hidden",
        expectedVersion: 1,
        operationId: "op",
      } as never),
    ).rejects.toBe(problem);
  });

  it("applies one batch of the chosen operation", async () => {
    const progress = { state: "applying" };
    mockClient.POST.mockResolvedValue({ data: progress, error: undefined });
    const { result } = renderHook(() => useApplyHistoricalOperation(), {
      wrapper,
    });
    let resolved: unknown;
    await act(async () => {
      resolved = await result.current.mutateAsync("op-1");
    });
    expect(resolved).toBe(progress);
    expect(mockClient.POST).toHaveBeenCalledWith(
      "/api/historical-reclassifications/{id}/apply",
      expect.objectContaining({
        params: { path: { id: "op-1" } },
        body: { limit: 100 },
      }),
    );
  });

  it("replays the caller's undo body unchanged", async () => {
    mockClient.POST.mockResolvedValue({
      data: { state: "undone" },
      error: undefined,
    });
    const { result } = renderHook(() => useUndoHistoricalOperation(), {
      wrapper,
    });
    const body = { taxonomyRevisionId: "rev", reason: "Undo", limit: 100 };
    await act(async () => {
      await result.current.mutateAsync({ id: "op-2", body });
    });
    expect(mockClient.POST).toHaveBeenCalledWith(
      "/api/historical-reclassifications/{id}/undo",
      expect.objectContaining({ params: { path: { id: "op-2" } }, body }),
    );
  });

  it("sends an apply while offline instead of pausing the awaited batch", async () => {
    onlineManager.setOnline(false);
    const progress = { state: "applying" };
    mockClient.POST.mockResolvedValue({ data: progress, error: undefined });
    const { result } = renderHook(() => useApplyHistoricalOperation(), {
      wrapper,
    });
    let pending!: Promise<unknown>;
    act(() => {
      pending = result.current.mutateAsync("op-1");
    });
    await waitFor(() => expect(mockClient.POST).toHaveBeenCalledTimes(1));
    await expect(pending).resolves.toBe(progress);
    expect(result.current.isPaused).toBe(false);
  });
});

describe("useHistoricalOperation", () => {
  /** The interval the hook's observer asks for, given the query as it now stands. */
  function pollInterval(operationId: string) {
    const query = cache
      .getQueryCache()
      .find({ queryKey: queryKeys.historicalOperation(operationId) })!;
    const option = query.observers[0].options.refetchInterval;
    return typeof option === "function"
      ? option(query as Parameters<typeof option>[0])
      : option;
  }

  const progress = (state: HistoricalOperationState) => ({
    operationId: "op-1",
    state,
    total: 3,
    applied: 1,
    conflicted: 0,
    skipped: 0,
    pending: 2,
    undone: 0,
    undoConflicted: 0,
    undoSkipped: 0,
  });

  it("does not poll before the operation loads", () => {
    mockClient.GET.mockReturnValue(new Promise(() => {}));
    renderHook(() => useHistoricalOperation("op-1"), { wrapper });
    expect(pollInterval("op-1")).toBe(false);
  });

  it.each<[HistoricalOperationState, number | false]>([
    ["preview", 5_000],
    ["applying", 5_000],
    ["undoing", 5_000],
    ["completed", false],
    ["cancelled", false],
    ["undone", false],
  ])("for a %s operation polls every %s", async (state, interval) => {
    mockClient.GET.mockResolvedValue({ data: progress(state), error: undefined });
    const { result } = renderHook(() => useHistoricalOperation("op-1"), {
      wrapper,
    });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(pollInterval("op-1")).toBe(interval);
  });

  const unavailable = { status: 503, detail: "Service unavailable" };

  it("rereads after a temporary failure of the first read", async () => {
    mockClient.GET.mockResolvedValue({ data: undefined, error: unavailable });
    const { result } = renderHook(() => useHistoricalOperation("op-1"), {
      wrapper,
    });
    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(pollInterval("op-1")).toBe(FIRST_LOAD_RECOVERY_POLL_MS);
  });

  it("does not reread an operation that is not found", async () => {
    mockClient.GET.mockResolvedValue({
      data: undefined,
      error: { status: 404, detail: "Operation op-1 not found" },
    });
    const { result } = renderHook(() => useHistoricalOperation("op-1"), {
      wrapper,
    });
    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(pollInterval("op-1")).toBe(false);
  });

  describe("first-load recovery over time", () => {
    beforeEach(() => vi.useFakeTimers());
    afterEach(() => vi.useRealTimers());

    /** Advances past one recovery interval and flushes the observer notification queued at it. */
    async function nextRecoveryTick() {
      await act(async () =>
        vi.advanceTimersByTimeAsync(FIRST_LOAD_RECOVERY_POLL_MS),
      );
      await act(async () => vi.advanceTimersByTimeAsync(1));
    }

    it("recovers when a reread succeeds after a temporary failure", async () => {
      const loaded = progress("applying");
      mockClient.GET.mockResolvedValueOnce({
        data: undefined,
        error: unavailable,
      }).mockResolvedValue({ data: loaded, error: undefined });
      const { result } = renderHook(() => useHistoricalOperation("op-1"), {
        wrapper,
      });
      await act(async () => vi.advanceTimersByTimeAsync(0));
      expect(result.current.isError).toBe(true);
      expect(mockClient.GET).toHaveBeenCalledTimes(1);

      await nextRecoveryTick();

      expect(mockClient.GET).toHaveBeenCalledTimes(2);
      expect(result.current.isSuccess).toBe(true);
      expect(result.current.data).toEqual(loaded);
    });

    it("stops rereading after the recovery attempts are spent", async () => {
      mockClient.GET.mockResolvedValue({ data: undefined, error: unavailable });
      const { result } = renderHook(() => useHistoricalOperation("op-1"), {
        wrapper,
      });
      await act(async () => vi.advanceTimersByTimeAsync(0));

      for (let read = 2; read <= FIRST_LOAD_RECOVERY_ATTEMPTS; read++) {
        await nextRecoveryTick();
        expect(mockClient.GET).toHaveBeenCalledTimes(read);
      }
      expect(pollInterval("op-1")).toBe(false);

      await act(async () =>
        vi.advanceTimersByTimeAsync(FIRST_LOAD_RECOVERY_POLL_MS * 3),
      );
      expect(mockClient.GET).toHaveBeenCalledTimes(
        FIRST_LOAD_RECOVERY_ATTEMPTS,
      );
      expect(result.current.isError).toBe(true);
    });
  });
});
