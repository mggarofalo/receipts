import { it, expect, vi, beforeEach, type Mock } from "vitest";
import { renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createElement, type ReactNode } from "react";

vi.mock("@/lib/api-client", () => ({
  client: {
    GET: vi.fn(),
    POST: vi.fn(),
    PUT: vi.fn(),
    DELETE: vi.fn(),
  },
}));

vi.mock("sonner", () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn() },
}));

import { client } from "@/lib/api-client";
import { useDeletedSubcategories } from "./useSubcategories";

function createWrapper() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false, gcTime: 0 } },
  });
  return function Wrapper({ children }: { children: ReactNode }) {
    return createElement(
      QueryClientProvider,
      { client: queryClient },
      children,
    );
  };
}

beforeEach(() => {
  vi.clearAllMocks();
});

it("loads every deleted legacy child category before trash can purge it", async () => {
  (client.GET as Mock)
    .mockResolvedValueOnce({
      data: {
        data: Array.from({ length: 500 }, (_, i) => ({
          id: String(i),
          name: `Category ${i}`,
        })),
        total: 501,
      },
      error: undefined,
    })
    .mockResolvedValueOnce({
      data: { data: [{ id: "500", name: "Last category" }], total: 501 },
      error: undefined,
    });
  const { result } = renderHook(() => useDeletedSubcategories(), {
    wrapper: createWrapper(),
  });
  await waitFor(() => expect(result.current.isSuccess).toBe(true));
  expect(result.current.data).toHaveLength(501);
  expect(client.GET).toHaveBeenCalledTimes(2);
  expect(client.GET).toHaveBeenLastCalledWith("/api/subcategories/deleted", {
    params: { query: { offset: 500, limit: 500 } },
    signal: expect.any(AbortSignal),
  });
});
