import { createElement, type ReactNode } from "react";
import { act, renderHook, waitFor } from "@testing-library/react";
import { onlineManager, QueryClientProvider } from "@tanstack/react-query";
import { createQueryClient } from "@/test/test-utils";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import { queryKeys } from "@/lib/query-invalidation";
import { useApiKeys, useCreateApiKey, useRevokeApiKey } from "./useApiKeys";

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

describe("useApiKeys", () => {
  it("caches the user's keys and treats a missing body as no keys", async () => {
    mockClient.GET.mockResolvedValue({ data: undefined, error: undefined });
    const { result } = renderHook(() => useApiKeys("user-1"), { wrapper });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual([]);
    expect(cache.getQueryData(queryKeys.apiKeysFor("user-1"))).toEqual([]);
  });

  it("aborts the in-flight request when the query is cancelled", async () => {
    let requestSignal: AbortSignal | undefined;
    mockClient.GET.mockImplementation(
      (_path: string, init?: { signal?: AbortSignal }) => {
        requestSignal = init?.signal;
        // Like fetch: stay pending until the signal aborts, then reject.
        return new Promise((_, reject) => {
          requestSignal?.addEventListener("abort", () =>
            reject(requestSignal?.reason),
          );
        });
      },
    );
    const { unmount } = renderHook(() => useApiKeys("user-1"), { wrapper });
    await waitFor(() => expect(requestSignal).toBeDefined());
    expect(requestSignal?.aborted).toBe(false);

    await cache.cancelQueries({ queryKey: queryKeys.apiKeysFor("user-1") });

    expect(requestSignal?.aborted).toBe(true);
    unmount();
  });
});

describe("useCreateApiKey", () => {
  it("omits an empty expiry, refreshes every user's keys and reports the key", async () => {
    cache.setQueryData(queryKeys.apiKeysFor("user-1"), []);
    const created = { rawKey: "secret" };
    mockClient.POST.mockResolvedValue({ data: created, error: undefined });
    const onSuccess = vi.fn();
    const { result } = renderHook(
      () => useCreateApiKey({ onSuccess, onError: vi.fn() }),
      { wrapper },
    );
    await act(async () => {
      await result.current.mutateAsync({
        name: "CI",
        expiresAt: "",
        bypassRateLimit: false,
      });
    });
    expect(mockClient.POST).toHaveBeenCalledWith("/api/apikeys", {
      body: { name: "CI", expiresAt: undefined, bypassRateLimit: false },
    });
    expect(onSuccess).toHaveBeenCalledWith(created);
    expect(
      cache.getQueryState(queryKeys.apiKeysFor("user-1"))?.isInvalidated,
    ).toBe(true);
  });
});

describe("useRevokeApiKey", () => {
  it("calls the caller's error handler on failure", async () => {
    mockClient.DELETE.mockResolvedValue({
      data: undefined,
      error: { status: 500 },
    });
    const onError = vi.fn();
    const onSuccess = vi.fn();
    const { result } = renderHook(
      () => useRevokeApiKey({ onSuccess, onError }),
      { wrapper },
    );
    await act(async () => {
      await result.current.mutateAsync("key-1").catch(() => {});
    });
    expect(onError).toHaveBeenCalledTimes(1);
    expect(onSuccess).not.toHaveBeenCalled();
  });

  it("sends a revoke while offline so the awaiting page settles", async () => {
    onlineManager.setOnline(false);
    const problem = { status: 503, detail: "Unavailable" };
    mockClient.DELETE.mockResolvedValue({ data: undefined, error: problem });
    const onError = vi.fn();
    const { result } = renderHook(
      () => useRevokeApiKey({ onSuccess: vi.fn(), onError }),
      { wrapper },
    );
    let pending!: Promise<unknown>;
    act(() => {
      pending = result.current
        .mutateAsync("key-1")
        .catch((error: unknown) => error);
    });
    await waitFor(() => expect(mockClient.DELETE).toHaveBeenCalledTimes(1));
    expect(await pending).toBe(problem);
    expect(onError).toHaveBeenCalledTimes(1);
  });
});
