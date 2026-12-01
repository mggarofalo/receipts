import { createElement, type ReactNode } from "react";
import { act, renderHook, waitFor } from "@testing-library/react";
import { QueryClientProvider } from "@tanstack/react-query";
import type { components } from "@/generated/api";
import { createQueryClient } from "@/test/test-utils";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import { queryKeys } from "@/lib/query-invalidation";
import { FIRST_LOAD_RECOVERY_POLL_MS } from "@/lib/first-load-recovery";
import {
  useCategoryAssistanceStatus,
  useCategoryAssistanceSuggestions,
  useDecideSuggestion,
  useHistoricalAssistanceRecovery,
  useHistoricalAssistanceRequest,
  useSaveCategoryAssistanceSettings,
} from "./useCategoryAssistance";

vi.mock("@/lib/api-client", () => ({ client: mockClient }));

type Status = components["schemas"]["CategoryAssistanceStatusResponse"];

let cache: ReturnType<typeof createQueryClient>;
function wrapper({ children }: { children: ReactNode }) {
  return createElement(QueryClientProvider, { client: cache }, children);
}

const ready = {
  capability: "ready",
  suggestionsAvailable: true,
  consentEnabled: true,
} as Status;

beforeEach(() => {
  resetMockClient();
  cache = createQueryClient();
});

describe("useCategoryAssistanceStatus", () => {
  it("reads the status once under the shared key with a cancellation signal", async () => {
    mockClient.GET.mockResolvedValue({ data: ready, error: undefined });
    const { result } = renderHook(
      () => [useCategoryAssistanceStatus(), useCategoryAssistanceStatus()],
      { wrapper },
    );

    await waitFor(() => expect(result.current[0].isSuccess).toBe(true));
    expect(result.current[1].data).toEqual(ready);
    expect(cache.getQueryData(queryKeys.categoryAssistanceStatus)).toEqual(
      ready,
    );
    expect(mockClient.GET).toHaveBeenCalledTimes(1);
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/category-assistance/status",
      expect.objectContaining({ signal: expect.any(AbortSignal) }),
    );
  });

  it("surfaces a failed read locally without retrying", async () => {
    const problem = { status: 503, detail: "Status unavailable" };
    mockClient.GET.mockResolvedValue({ data: undefined, error: problem });
    const { result } = renderHook(() => useCategoryAssistanceStatus(), {
      wrapper,
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toBe(problem);
    expect(mockClient.GET).toHaveBeenCalledTimes(1);
  });

  it("polls when a caller asks for a refetch interval", () => {
    mockClient.GET.mockResolvedValue({ data: ready, error: undefined });
    renderHook(() => useCategoryAssistanceStatus({ refetchInterval: 15_000 }), {
      wrapper,
    });
    const query = cache
      .getQueryCache()
      .find({ queryKey: queryKeys.categoryAssistanceStatus });
    expect(
      query?.observers.some((o) => o.options.refetchInterval === 15_000),
    ).toBe(true);
  });
});

describe("useCategoryAssistanceSuggestions", () => {
  it("caches each user's review page under its own key", async () => {
    const page = { total: 0, items: [] };
    mockClient.GET.mockResolvedValue({ data: page, error: undefined });
    const { result } = renderHook(
      () =>
        useCategoryAssistanceSuggestions({
          userId: "u1",
          review: "later",
          offset: 25,
          enabled: true,
        }),
      { wrapper },
    );
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/category-assistance/suggestions",
      expect.objectContaining({
        params: { query: { offset: 25, limit: 25, review: "later" } },
      }),
    );
    expect(
      cache.getQueryData(
        queryKeys.categoryAssistanceSuggestionList("u1", "later", 25),
      ),
    ).toEqual(page);
  });
});

describe("status-branching writes", () => {
  it("resolves a settings conflict with the raw response", async () => {
    const conflict = {
      data: undefined,
      error: { status: 409 },
      response: { status: 409 },
    };
    mockClient.PUT.mockResolvedValue(conflict);
    const { result } = renderHook(() => useSaveCategoryAssistanceSettings(), {
      wrapper,
    });
    let outcome: unknown;
    await act(async () => {
      outcome = await result.current.mutateAsync({
        enabled: false,
        provider: null,
        model: null,
        dailyLimit: 10,
        pendingLimit: 2,
        autoApply: true,
        expectedRevision: "rev",
      });
    });
    expect(outcome).toBe(conflict);
  });

  it("sends a dismissal to the dismiss endpoint", async () => {
    mockClient.POST.mockResolvedValue({
      data: { affectedItemIds: [] },
      error: undefined,
      response: { status: 200 },
    });
    const { result } = renderHook(() => useDecideSuggestion("a1"), {
      wrapper,
    });
    await act(async () => {
      await result.current.mutateAsync({
        kind: "dismiss",
        body: { operationId: "op" },
      });
    });
    expect(mockClient.POST).toHaveBeenCalledWith(
      "/api/category-assistance/suggestions/{attemptId}/dismiss",
      expect.objectContaining({
        params: { path: { attemptId: "a1" } },
        body: { operationId: "op" },
      }),
    );
  });
});

describe("useDecideSuggestion", () => {
  it.each([
    [
      "a successful decision",
      {
        data: { affectedItemIds: [] },
        error: undefined,
        response: { status: 200 },
      },
    ],
    [
      "a refused decision",
      { data: undefined, error: { status: 409 }, response: { status: 409 } },
    ],
  ])("refreshes every historical request after %s", async (_label, outcome) => {
    mockClient.POST.mockResolvedValue(outcome);
    const requestKey = queryKeys.historicalAssistanceRequest("actor", "op");
    // Nothing observes this entry; keep it cached so its invalidation can be read back.
    cache.setQueryDefaults(requestKey, { gcTime: Infinity });
    cache.setQueryData(requestKey, { operationId: "op" });
    const { result } = renderHook(() => useDecideSuggestion("a1"), {
      wrapper,
    });
    await act(async () => {
      await result.current.mutateAsync({
        kind: "dismiss",
        body: { operationId: "op" },
      });
    });
    await waitFor(() =>
      expect(cache.getQueryState(requestKey)?.isInvalidated).toBe(true),
    );
  });
});

describe("useHistoricalAssistanceRecovery", () => {
  it("reconciles received progress and keeps the storage outcome", async () => {
    const progress = { operationId: "op", state: "ready", groups: [] };
    mockClient.GET.mockResolvedValue({ data: progress, error: undefined });
    const reconcile = vi.fn().mockReturnValue("Storage failed");
    const { result } = renderHook(
      () => useHistoricalAssistanceRecovery("actor", "op", true, reconcile),
      { wrapper },
    );
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(reconcile).toHaveBeenCalledWith(progress);
    expect(result.current.data).toEqual({
      progress,
      storageError: "Storage failed",
    });
    expect(
      cache.getQueryData(queryKeys.historicalAssistanceRecovery("actor", "op")),
    ).toEqual(result.current.data);
  });
});

describe("useHistoricalAssistanceRequest", () => {
  type RequestState =
    components["schemas"]["CategoryAssistanceHistoricalProgress"]["state"];

  function pollInterval() {
    const query = cache.getQueryCache().find({
      queryKey: queryKeys.historicalAssistanceRequest("actor", "op"),
    })!;
    const option = query.observers[0].options.refetchInterval;
    return typeof option === "function"
      ? option(query as Parameters<typeof option>[0])
      : option;
  }

  it("does not poll before the request loads", () => {
    mockClient.GET.mockReturnValue(new Promise(() => {}));
    renderHook(() => useHistoricalAssistanceRequest("actor", "op", true), {
      wrapper,
    });
    expect(pollInterval()).toBe(false);
  });

  describe("first-load recovery over time", () => {
    beforeEach(() => vi.useFakeTimers());
    afterEach(() => vi.useRealTimers());

    function renderRequest() {
      return renderHook(
        () => useHistoricalAssistanceRequest("actor", "op", true),
        { wrapper },
      );
    }

    it("rereads after a temporary failure of the first read", async () => {
      const loaded = progressOf("pending", [["suggested"]]);
      mockClient.GET.mockResolvedValueOnce({
        data: undefined,
        error: { status: 503, detail: "Service unavailable" },
      }).mockResolvedValue({ data: loaded, error: undefined });
      const { result } = renderRequest();
      await act(async () => vi.advanceTimersByTimeAsync(0));
      expect(result.current.isError).toBe(true);
      expect(mockClient.GET).toHaveBeenCalledTimes(1);

      await act(async () =>
        vi.advanceTimersByTimeAsync(FIRST_LOAD_RECOVERY_POLL_MS),
      );
      await act(async () => vi.advanceTimersByTimeAsync(1));

      expect(mockClient.GET).toHaveBeenCalledTimes(2);
      expect(result.current.isSuccess).toBe(true);
      expect(result.current.data).toEqual(loaded);
    });

    it("does not reread a request that is not found", async () => {
      mockClient.GET.mockResolvedValue({
        data: undefined,
        error: { status: 404, detail: "Request op not found" },
      });
      const { result } = renderRequest();
      await act(async () => vi.advanceTimersByTimeAsync(0));
      expect(result.current.isError).toBe(true);

      await act(async () =>
        vi.advanceTimersByTimeAsync(FIRST_LOAD_RECOVERY_POLL_MS * 3),
      );

      expect(mockClient.GET).toHaveBeenCalledTimes(1);
      expect(result.current.isError).toBe(true);
    });
  });

  function progressOf(state: RequestState, groupStates: string[][]) {
    return {
      operationId: "op",
      createdAt: "2026-11-01T00:00:00Z",
      groupCount: groupStates.length,
      itemCount: groupStates.flat().length,
      state,
      groups: groupStates.map((states, index) => ({
        group: {
          store: "Store",
          rawDescription: `item ${index}`,
          itemCode: null,
        },
        itemCount: states.length,
        attemptIds: states.map((_, attempt) => `a${index}-${attempt}`),
        states,
        failureReasons: states.map(() => null),
      })),
    };
  }

  async function intervalFor(state: RequestState, groupStates: string[][]) {
    const progress = progressOf(state, groupStates);
    mockClient.GET.mockResolvedValue({ data: progress, error: undefined });
    const { result } = renderHook(
      () => useHistoricalAssistanceRequest("actor", "op", true),
      { wrapper },
    );
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(progress);
    return pollInterval();
  }

  it("polls a pending request every 5 seconds", async () => {
    expect(await intervalFor("pending", [["suggested"]])).toBe(5_000);
  });

  it.each<RequestState>(["ready", "partial", "failed"])(
    "stops polling a %s request whose attempts are all settled",
    async (state) => {
      expect(
        await intervalFor(state, [
          ["accepted", "dismissed"],
          ["stale", "failed"],
          ["abstained", "indeterminate"],
        ]),
      ).toBe(false);
    },
  );

  it.each<[RequestState, string]>([
    ["partial", "abstained"],
    ["failed", "indeterminate"],
    ["ready", "indeterminate"],
  ])(
    "stops polling a %s request whose remaining attempt is %s",
    async (state, settled) => {
      expect(
        await intervalFor(state, [["accepted"], ["dismissed", settled]]),
      ).toBe(false);
    },
  );

  it("stops polling a finished request with no groups", async () => {
    expect(await intervalFor("ready", [])).toBe(false);
  });

  it.each<[RequestState, string]>([
    ["ready", "suggested"],
    ["partial", "applied"],
    ["failed", "suggested"],
    ["ready", "some-future-state"],
  ])(
    "keeps polling a %s request every 15 seconds while an attempt is %s",
    async (state, changeable) => {
      expect(
        await intervalFor(state, [["accepted"], ["dismissed", changeable]]),
      ).toBe(15_000);
    },
  );
});
