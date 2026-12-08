import { describe, it, expect, vi, beforeEach, type Mock } from "vitest";
import { act, renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createElement, type ReactNode } from "react";

vi.mock("@/lib/api-client", () => ({
  client: { GET: vi.fn(), POST: vi.fn(), PUT: vi.fn(), DELETE: vi.fn() },
}));

vi.mock("sonner", () => ({
  toast: {
    success: vi.fn(),
    error: vi.fn(),
    info: vi.fn(),
    warning: vi.fn(),
  },
}));

import { client } from "@/lib/api-client";
import { BulkChunkError } from "@/lib/send-in-chunks";
import { localErrorPolicy } from "@/lib/request-error-policy";
import { useBulkPushYnabTransactions, useSyncYnabMemosBulk } from "./useYnab";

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

const ids = (count: number) => Array.from({ length: count }, (_, i) => `r${i}`);

function sentIds(): string[][] {
  return (client.POST as Mock).mock.calls.map(
    ([, options]) =>
      (options as { body: { receiptIds: string[] } }).body.receiptIds,
  );
}

function pushed(receiptIds: string[]) {
  return {
    data: {
      results: receiptIds.map((receiptId) => ({
        receiptId,
        result: {
          success: true,
          pushedTransactions: [],
          operationStatus: "synced",
        },
      })),
    },
  };
}

// Both bulk endpoints refuse more than 100 IDs (RECEIPTS-1364).
describe("bulk YNAB actions in chunks", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("pushes 250 receipts as 100, 100 and 50, combining the results in order", async () => {
    let release: () => void = () => {};
    (client.POST as Mock)
      .mockImplementationOnce(async (_path, { body }) =>
        pushed(body.receiptIds),
      )
      .mockImplementationOnce(
        (_path, { body }) =>
          new Promise((resolve) => {
            release = () => resolve(pushed(body.receiptIds));
          }),
      )
      .mockImplementationOnce(async (_path, { body }) =>
        pushed(body.receiptIds),
      );

    const { result } = renderHook(() => useBulkPushYnabTransactions(), {
      wrapper: createWrapper(),
    });

    let done!: Promise<unknown>;
    act(() => {
      done = result.current.mutateAsync(ids(250));
    });
    await waitFor(() =>
      expect(result.current.progress).toEqual({ done: 100, total: 250 }),
    );
    act(() => release());
    const data = (await done) as { results: { receiptId: string }[] };

    expect(sentIds().map((chunk) => chunk.length)).toEqual([100, 100, 50]);
    expect(data.results.map((r) => r.receiptId)).toEqual(ids(250));
    await waitFor(() => expect(result.current.progress).toBeNull());
  });

  it("sends a list of 100 or fewer as one request without progress", async () => {
    (client.POST as Mock).mockImplementation(async (_path, { body }) =>
      pushed(body.receiptIds),
    );
    const { result } = renderHook(() => useBulkPushYnabTransactions(), {
      wrapper: createWrapper(),
    });

    await act(() => result.current.mutateAsync(ids(100)));

    expect(sentIds().map((chunk) => chunk.length)).toEqual([100]);
    expect(result.current.progress).toBeNull();
  });

  it("gives each bulk request a longer timeout than the default", async () => {
    (client.POST as Mock).mockImplementation(async (_path, { body }) =>
      pushed(body.receiptIds),
    );
    const { result } = renderHook(() => useBulkPushYnabTransactions(), {
      wrapper: createWrapper(),
    });

    await act(() => result.current.mutateAsync(ids(1)));

    const [, init] = (client.POST as Mock).mock.calls[0];
    expect(init.middleware).toHaveLength(
      localErrorPolicy.request.middleware.length + 1,
    );
  });

  it("stops after a failed chunk and says how many receipts were processed", async () => {
    (client.POST as Mock)
      .mockImplementationOnce(async (_path, { body }) =>
        pushed(body.receiptIds),
      )
      .mockResolvedValueOnce({
        error: { status: 503, detail: "YNAB is down." },
      });

    const { result } = renderHook(() => useBulkPushYnabTransactions(), {
      wrapper: createWrapper(),
    });

    let caught: unknown;
    await act(async () => {
      await result.current.mutateAsync(ids(250)).catch((e: unknown) => {
        caught = e;
      });
    });

    expect(client.POST).toHaveBeenCalledTimes(2);
    expect(caught).toBeInstanceOf(BulkChunkError);
    expect((caught as BulkChunkError).detail).toBe(
      "Stopped after 100 of 250 receipts. YNAB is down.",
    );
  });

  it("syncs 150 receipts' memos as 100 and 50 and combines the results", async () => {
    (client.POST as Mock).mockImplementation(async (_path, { body }) => ({
      data: {
        results: (body.receiptIds as string[]).map((receiptId) => ({
          localTransactionId: `t-${receiptId}`,
          receiptId,
          outcome: "alreadySynced",
        })),
      },
    }));

    const { result } = renderHook(() => useSyncYnabMemosBulk(), {
      wrapper: createWrapper(),
    });
    const data = await act(() => result.current.mutateAsync(ids(150)));

    expect(client.POST).toHaveBeenCalledWith(
      "/api/ynab/sync-memos/bulk",
      expect.anything(),
    );
    expect(sentIds().map((chunk) => chunk.length)).toEqual([100, 50]);
    expect(data.results).toHaveLength(150);
  });
});
