import { createElement, type ReactNode } from "react";
import { act, renderHook, waitFor } from "@testing-library/react";
import { QueryClientProvider } from "@tanstack/react-query";
import { createQueryClient } from "@/test/test-utils";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import { queryKeys } from "@/lib/query-invalidation";
import {
  useCheckJevConnection,
  useJevConnectionStatus,
} from "./useJevConnection";

vi.mock("@/lib/api-client", () => ({ client: mockClient }));

let cache: ReturnType<typeof createQueryClient>;
function wrapper({ children }: { children: ReactNode }) {
  return createElement(QueryClientProvider, { client: cache }, children);
}

beforeEach(() => {
  resetMockClient();
  cache = createQueryClient();
});

describe("useJevConnectionStatus", () => {
  it("fails locally, without retry, when the status is unavailable", async () => {
    mockClient.GET.mockResolvedValue({ data: undefined, error: undefined });
    const { result } = renderHook(() => useJevConnectionStatus(), { wrapper });
    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error?.message).toBe("Connection status unavailable");
    expect(mockClient.GET).toHaveBeenCalledTimes(1);
  });
});

describe("useCheckJevConnection", () => {
  it("replaces the cached status with the check result", async () => {
    const checked = { state: "connected", models: ["m"] };
    mockClient.POST.mockResolvedValue({ data: checked, error: undefined });
    const { result } = renderHook(() => useCheckJevConnection(), { wrapper });
    await act(async () => {
      await result.current.mutateAsync();
    });
    expect(cache.getQueryData(queryKeys.jevConnection)).toEqual(checked);
  });
});
