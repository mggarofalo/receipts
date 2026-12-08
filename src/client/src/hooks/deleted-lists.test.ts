import { describe, it, expect, vi, beforeEach, type Mock } from "vitest";
import { renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createElement, type ReactNode } from "react";

vi.mock("@/lib/api-client", () => ({
  client: { GET: vi.fn(), POST: vi.fn(), PUT: vi.fn(), DELETE: vi.fn() },
}));

vi.mock("sonner", () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn() },
}));

import { client } from "@/lib/api-client";
import { TRASH_CHANGED_MESSAGE } from "@/lib/fetch-all-trashed";
import { useDeletedReceipts } from "./useReceipts";
import { useDeletedReceiptItems } from "./useReceiptItems";
import { useDeletedTransactions } from "./useTransactions";
import { useDeletedAdjustments } from "./useAdjustments";
import { useDeletedItemTemplates } from "./useItemTemplates";
import { useDeletedCategories } from "./useCategories";
import { useDeletedSubcategories } from "./useSubcategories";

function createWrapper() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false, gcTime: 0 } },
  });
  return function Wrapper({ children }: { children: ReactNode }) {
    return createElement(QueryClientProvider, { client: queryClient }, children);
  };
}

function rows(from: number, count: number) {
  return Array.from({ length: count }, (_, i) => ({ id: String(from + i) }));
}

// The Recycle Bin lists what Empty Trash purges, so each list it reads must
// come back whole, never as a first page (RECEIPTS-1307).
const hooks = [
  ["receipts", useDeletedReceipts, "/api/receipts/deleted"],
  ["receipt items", useDeletedReceiptItems, "/api/receipt-items/deleted"],
  ["transactions", useDeletedTransactions, "/api/transactions/deleted"],
  ["adjustments", useDeletedAdjustments, "/api/adjustments/deleted"],
  ["item templates", useDeletedItemTemplates, "/api/item-templates/deleted"],
  ["categories", useDeletedCategories, "/api/categories/deleted"],
  ["subcategories", useDeletedSubcategories, "/api/subcategories/deleted"],
] as const;

describe.each(hooks)("deleted %s", (_name, useDeleted, path) => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("reads every page and counts every row", async () => {
    (client.GET as Mock)
      .mockResolvedValueOnce({ data: { data: rows(0, 500), total: 520 } })
      .mockResolvedValueOnce({ data: { data: rows(500, 20), total: 520 } });

    const { result } = renderHook(() => useDeleted(), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toHaveLength(520);
    expect(result.current.total).toBe(520);
    expect(client.GET).toHaveBeenCalledTimes(2);
    expect(client.GET).toHaveBeenLastCalledWith(path, {
      params: { query: { offset: 500, limit: 500 } },
      signal: expect.any(AbortSignal),
    });
  });

  it("fails instead of stitching pages when the trash changes mid-read", async () => {
    (client.GET as Mock)
      .mockResolvedValueOnce({ data: { data: rows(0, 500), total: 520 } })
      .mockResolvedValueOnce({ data: { data: rows(500, 21), total: 521 } });

    const { result } = renderHook(() => useDeleted(), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toEqual(new Error(TRASH_CHANGED_MESSAGE));
  });
});
