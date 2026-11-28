import { renderHook, waitFor } from "@testing-library/react";
import { createQueryWrapper } from "@/test/test-utils";
import {
  fetchUncategorizedItemsReportPage,
  useUncategorizedItemsReport,
} from "./useUncategorizedItemsReport";

vi.mock("@/lib/api-client", () => ({
  client: {
    GET: vi.fn(),
  },
}));

import { client } from "@/lib/api-client";
const mockClient = vi.mocked(client);

describe("useUncategorizedItemsReport", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("fetches report data with default parameters", async () => {
    const mockData = {
      totalCount: 2,
      suggestionsAvailable: true,
      items: [
        {
          id: "item-1",
          receiptId: "receipt-1",
          receiptItemCode: "ABC",
          description: "Test Item",
          location: "Corner Market",
          quantity: 1,
          unitPrice: 5.0,
          totalAmount: 5.0,
          totalAmountCurrency: "USD",
          classificationState: "missing_assignment",
          assignmentId: null,
          categoryId: null,
          taxonomyRevisionId: null,
        },
      ],
    };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(() => useUncategorizedItemsReport(), {
      wrapper: createQueryWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(mockData);
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/uncategorized-items",
      {
        params: {
          query: {
            sortBy: undefined,
            sortDirection: undefined,
            page: undefined,
            pageSize: undefined,
            suggestion: undefined,
          },
        },
        signal: expect.any(AbortSignal),
      },
    );
  });

  it("passes custom parameters", async () => {
    const mockData = { totalCount: 0, items: [], suggestionsAvailable: true };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(
      () =>
        useUncategorizedItemsReport({
          sortBy: "total",
          sortDirection: "desc",
          page: 2,
          pageSize: 25,
          suggestion: "with",
        }),
      { wrapper: createQueryWrapper() },
    );

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/uncategorized-items",
      {
        params: {
          query: {
            sortBy: "total",
            sortDirection: "desc",
            page: 2,
            pageSize: 25,
            suggestion: "with",
          },
        },
        signal: expect.any(AbortSignal),
      },
    );
  });

  it("refetches when the suggestion filter changes", async () => {
    mockClient.GET.mockResolvedValue({
      data: { totalCount: 0, items: [], suggestionsAvailable: true },
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result, rerender } = renderHook(
      ({ suggestion }: { suggestion: "any" | "with" | "without" }) =>
        useUncategorizedItemsReport({ suggestion }),
      {
        wrapper: createQueryWrapper(),
        initialProps: { suggestion: "with" },
      },
    );
    await waitFor(() => expect(result.current.isSuccess).toBe(true));

    rerender({ suggestion: "without" });

    await waitFor(() => expect(mockClient.GET).toHaveBeenCalledTimes(2));
    expect(mockClient.GET).toHaveBeenLastCalledWith(
      "/api/reports/uncategorized-items",
      {
        params: {
          query: expect.objectContaining({ suggestion: "without" }),
        },
        signal: expect.any(AbortSignal),
      },
    );
  });

  it("throws when API returns an error", async () => {
    const apiError = { message: "Server error" };
    mockClient.GET.mockResolvedValue({
      data: undefined,
      error: apiError,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(() => useUncategorizedItemsReport(), {
      wrapper: createQueryWrapper(),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toEqual(apiError);
  });
});

describe("fetchUncategorizedItemsReportPage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("requests one page with the given parameters and signal", async () => {
    const page = { totalCount: 0, items: [] };
    mockClient.GET.mockResolvedValue({
      data: page,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);
    const signal = new AbortController().signal;

    const result = await fetchUncategorizedItemsReportPage(
      {
        sortBy: "total",
        sortDirection: "desc",
        page: 3,
        pageSize: 100,
        suggestion: "with",
      },
      signal,
    );

    expect(result).toBe(page);
    expect(mockClient.GET).toHaveBeenCalledWith("/api/reports/uncategorized-items", {
      params: {
        query: {
          sortBy: "total",
          sortDirection: "desc",
          page: 3,
          pageSize: 100,
          suggestion: "with",
        },
      },
      signal,
    });
  });

  it("throws the client error", async () => {
    const apiError = { status: 500, title: "Server error" };
    mockClient.GET.mockResolvedValue({
      data: undefined,
      error: apiError,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    await expect(fetchUncategorizedItemsReportPage({})).rejects.toBe(apiError);
  });
});
