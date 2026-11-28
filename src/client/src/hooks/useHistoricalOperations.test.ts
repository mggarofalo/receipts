import { createElement, type ReactNode } from "react";
import { act, renderHook, waitFor } from "@testing-library/react";
import { onlineManager, QueryClientProvider } from "@tanstack/react-query";
import { createQueryClient } from "@/test/test-utils";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import { queryKeys } from "@/lib/query-invalidation";
import {
  useApplyHistoricalOperation,
  useAutomaticClassificationActivity,
  useHistoricalGroups,
  useHistoricalOperationItems,
  useSetHistoricalDisposition,
  useUndoHistoricalOperation,
} from "./useHistoricalOperations";

vi.mock("@/lib/api-client", () => ({ client: mockClient }));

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
