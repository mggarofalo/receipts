import { describe, it, expect, vi, beforeEach, type Mock } from "vitest";
import { renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createElement, type ReactNode } from "react";

vi.mock("@/lib/api-client", () => ({
  client: { GET: vi.fn(), POST: vi.fn() },
}));
vi.mock("sonner", () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn() },
}));

import { client } from "@/lib/api-client";
import { toast } from "sonner";
import {
  useMarkYnabPushInYnab,
  useMarkYnabPushNotInYnab,
  useYnabPushReviews,
} from "./useYnab";

function createWrapper() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false, gcTime: 0 } },
  });
  return function Wrapper({ children }: { children: ReactNode }) {
    return createElement(QueryClientProvider, { client: queryClient }, children);
  };
}

const review = {
  localTransactionId: "tx-1",
  date: "2026-11-20",
  amount: -12000,
  ynabAccountId: "acc-1",
  error: "The earlier send could not be found by its saved reference.",
  candidates: [],
};

beforeEach(() => vi.clearAllMocks());

describe("useYnabPushReviews", () => {
  it("reads the receipt's payments that need review", async () => {
    (client.GET as Mock).mockResolvedValue({ data: { data: [review] } });

    const { result } = renderHook(() => useYnabPushReviews("r-1"), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.data).toEqual([review]));
    expect(client.GET).toHaveBeenCalledWith(
      "/api/ynab/receipts/{receiptId}/push-reviews",
      expect.objectContaining({ params: { path: { receiptId: "r-1" } } }),
    );
  });

  it("exposes a failed read as an error", async () => {
    (client.GET as Mock).mockResolvedValue({
      error: { title: "Bad Gateway", status: 502 },
    });

    const { result } = renderHook(() => useYnabPushReviews("r-1"), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
  });

  it("does not read when disabled", () => {
    renderHook(() => useYnabPushReviews("r-1", false), {
      wrapper: createWrapper(),
    });
    expect(client.GET).not.toHaveBeenCalled();
  });
});

describe("push review actions", () => {
  it("useMarkYnabPushInYnab posts the chosen YNAB transaction and toasts a settled payment", async () => {
    (client.POST as Mock).mockResolvedValue({
      data: { localTransactionId: "tx-1", resolved: true },
    });

    const { result } = renderHook(() => useMarkYnabPushInYnab(), {
      wrapper: createWrapper(),
    });
    const data = await result.current.mutateAsync({
      localTransactionId: "tx-1",
      ynabTransactionId: "yt-1",
    });

    expect(data.resolved).toBe(true);
    expect(client.POST).toHaveBeenCalledWith(
      "/api/ynab/push-reviews/{localTransactionId}/in-ynab",
      expect.objectContaining({
        params: { path: { localTransactionId: "tx-1" } },
        body: { ynabTransactionId: "yt-1" },
      }),
    );
    expect(toast.success).toHaveBeenCalledWith("Payment marked as in YNAB");
  });

  it("returns a refusal as data without a success toast", async () => {
    (client.POST as Mock).mockResolvedValue({
      data: {
        localTransactionId: "tx-1",
        resolved: false,
        error: "The YNAB transaction's amount does not match the payment.",
      },
    });

    const { result } = renderHook(() => useMarkYnabPushInYnab(), {
      wrapper: createWrapper(),
    });
    const data = await result.current.mutateAsync({
      localTransactionId: "tx-1",
      ynabTransactionId: "yt-1",
    });

    expect(data.error).toBe(
      "The YNAB transaction's amount does not match the payment.",
    );
    expect(toast.success).not.toHaveBeenCalled();
  });

  it("useMarkYnabPushNotInYnab posts to the not-in-YNAB action", async () => {
    (client.POST as Mock).mockResolvedValue({
      data: { localTransactionId: "tx-1", resolved: true },
    });

    const { result } = renderHook(() => useMarkYnabPushNotInYnab(), {
      wrapper: createWrapper(),
    });
    await result.current.mutateAsync({ localTransactionId: "tx-1" });

    expect(client.POST).toHaveBeenCalledWith(
      "/api/ynab/push-reviews/{localTransactionId}/not-in-ynab",
      expect.objectContaining({
        params: { path: { localTransactionId: "tx-1" } },
      }),
    );
    expect(toast.success).toHaveBeenCalledWith("Payment marked as not in YNAB");
  });

  it("throws a transport error", async () => {
    (client.POST as Mock).mockResolvedValue({
      error: { title: "Service Unavailable", status: 503 },
    });

    const { result } = renderHook(() => useMarkYnabPushNotInYnab(), {
      wrapper: createWrapper(),
    });

    await expect(
      result.current.mutateAsync({ localTransactionId: "tx-1" }),
    ).rejects.toBeTruthy();
  });
});
