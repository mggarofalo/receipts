import { describe, it, expect, vi, beforeEach, type Mock } from "vitest";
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
import { toast } from "sonner";
import {
  useItemTemplates,
  useDeletedItemTemplates,
  useRestoreItemTemplate,
} from "./useItemTemplates";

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

describe("useItemTemplates", () => {
  it("list query returns data on success", async () => {
    const templates = [
      {
        id: "1",
        name: "Grocery Item",
        description: "Default grocery template",
        defaultCategory: "Food",
        defaultSubcategory: "Produce",
        defaultUnitPrice: 1.0,
        defaultItemCode: "GRO",
      },
    ];
    (client.GET as Mock).mockResolvedValue({
      data: { data: templates, total: 1, offset: 0, limit: 50 },
      error: undefined,
    });

    const { result } = renderHook(() => useItemTemplates(), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(templates);
    expect(client.GET).toHaveBeenCalledWith("/api/item-templates", {
      middleware: expect.any(Array),
      signal: expect.any(AbortSignal),
      params: { query: { offset: 0, limit: 50 } },
    });
  });

  it("deleted item templates query returns data on success", async () => {
    const deleted = [{ id: "3", name: "Old Template", description: null }];
    (client.GET as Mock).mockResolvedValue({
      data: { data: deleted, total: 1, offset: 0, limit: 50 },
      error: undefined,
    });

    const { result } = renderHook(() => useDeletedItemTemplates(), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(deleted);
    expect(client.GET).toHaveBeenCalledWith("/api/item-templates/deleted", {
      signal: expect.any(AbortSignal),
      params: { query: { offset: 0, limit: 500 } },
    });
  });

  it("restore mutation calls POST and shows toast on success", async () => {
    (client.POST as Mock).mockResolvedValue({ error: undefined });

    const { result } = renderHook(() => useRestoreItemTemplate(), {
      wrapper: createWrapper(),
    });

    await result.current.mutateAsync("1");

    expect(client.POST).toHaveBeenCalledWith(
      "/api/item-templates/{id}/restore",
      { middleware: expect.any(Array), params: { path: { id: "1" } } },
    );
    expect(toast.success).toHaveBeenCalledWith("Item template restored");
  });

  it("restore mutation does not toast on failure (surfaced by the global handler)", async () => {
    (client.POST as Mock).mockResolvedValue({
      error: { message: "Server error" },
    });

    const { result } = renderHook(() => useRestoreItemTemplate(), {
      wrapper: createWrapper(),
    });

    result.current.mutate("1");

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(toast.error).not.toHaveBeenCalled();
  });

  it("list query throws on API error", async () => {
    (client.GET as Mock).mockResolvedValue({
      data: undefined,
      error: { message: "Server error" },
    });

    const { result } = renderHook(() => useItemTemplates(), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
  });

  it("list query passes sort parameters", async () => {
    (client.GET as Mock).mockResolvedValue({
      data: { data: [], total: 0, offset: 0, limit: 50 },
      error: undefined,
    });

    const { result } = renderHook(
      () => useItemTemplates(0, 50, "name", "asc"),
      {
        wrapper: createWrapper(),
      },
    );

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(client.GET).toHaveBeenCalledWith("/api/item-templates", {
      middleware: expect.any(Array),
      signal: expect.any(AbortSignal),
      params: {
        query: { offset: 0, limit: 50, sortBy: "name", sortDirection: "asc" },
      },
    });
  });

  it("list query returns total of 0 when data is undefined", async () => {
    (client.GET as Mock).mockResolvedValue({
      data: undefined,
      error: { message: "err" },
    });

    const { result } = renderHook(() => useItemTemplates(), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.total).toBe(0);
  });
});
