import { renderHook, waitFor } from "@testing-library/react";
import { createQueryWrapper } from "@/test/test-utils";
import {
  fetchOutOfBalanceReportPage,
  useOutOfBalanceReport,
} from "./useOutOfBalanceReport";

vi.mock("@/lib/api-client", () => ({
  client: {
    GET: vi.fn(),
  },
}));

import { client } from "@/lib/api-client";
const mockClient = vi.mocked(client);

describe("useOutOfBalanceReport", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("fetches report data with default parameters", async () => {
    const mockData = {
      totalCount: 2,
      totalDiscrepancy: 10.5,
      items: [
        {
          receiptId: "abc",
          location: "Store A",
          date: "2025-03-01",
          itemSubtotal: 10,
          taxAmount: 1,
          adjustmentTotal: 0,
          expectedTotal: 11,
          transactionTotal: 15,
          difference: -4,
        },
      ],
    };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(() => useOutOfBalanceReport(), {
      wrapper: createQueryWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(mockData);
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/out-of-balance",
      {
        params: {
          query: {
            sortBy: undefined,
            sortDirection: undefined,
            page: undefined,
            pageSize: undefined,
          },
        },
        signal: expect.any(AbortSignal),
      },
    );
  });

  it("passes custom parameters", async () => {
    const mockData = { totalCount: 0, totalDiscrepancy: 0, items: [] };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(
      () =>
        useOutOfBalanceReport({
          sortBy: "difference",
          sortDirection: "desc",
          page: 2,
          pageSize: 25,
        }),
      { wrapper: createQueryWrapper() },
    );

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/out-of-balance",
      {
        params: {
          query: {
            sortBy: "difference",
            sortDirection: "desc",
            page: 2,
            pageSize: 25,
          },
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

    const { result } = renderHook(() => useOutOfBalanceReport(), {
      wrapper: createQueryWrapper(),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toEqual(apiError);
  });
});

describe("fetchOutOfBalanceReportPage", () => {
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

    const result = await fetchOutOfBalanceReportPage(
      {
        sortBy: "difference",
        sortDirection: "desc",
        page: 3,
        pageSize: 100,
      },
      signal,
    );

    expect(result).toBe(page);
    expect(mockClient.GET).toHaveBeenCalledWith("/api/reports/out-of-balance", {
      params: {
        query: {
          sortBy: "difference",
          sortDirection: "desc",
          page: 3,
          pageSize: 100,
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

    await expect(fetchOutOfBalanceReportPage({})).rejects.toBe(apiError);
  });
});
