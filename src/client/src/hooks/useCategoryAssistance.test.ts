import { createElement, type ReactNode } from "react";
import { renderHook, waitFor } from "@testing-library/react";
import { QueryClientProvider } from "@tanstack/react-query";
import type { components } from "@/generated/api";
import { createQueryClient } from "@/test/test-utils";
import mockClient, { resetMockClient } from "@/test/mock-api-client";
import { queryKeys } from "@/lib/query-invalidation";
import { useCategoryAssistanceStatus } from "./useCategoryAssistance";

vi.mock("@/lib/api-client", () => ({ default: mockClient }));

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
