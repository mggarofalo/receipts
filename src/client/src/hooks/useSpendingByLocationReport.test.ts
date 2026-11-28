import { renderHook, waitFor } from "@testing-library/react";
import { createQueryWrapper } from "@/test/test-utils";
import {
  fetchSpendingByLocationReportPage,
  useSpendingByLocationReport,
} from "./useSpendingByLocationReport";

vi.mock("@/lib/api-client", () => ({
  client: {
    GET: vi.fn(),
  },
}));

import { client } from "@/lib/api-client";
const mockClient = vi.mocked(client);

describe("useSpendingByLocationReport", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("fetches report data with default parameters", async () => {
    const mockData = {
      totalCount: 2,
      grandTotal: 150.5,
      items: [
        {
          location: "Store A",
          visits: 5,
          total: 100.5,
          averagePerVisit: 20.1,
        },
      ],
    };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(() => useSpendingByLocationReport(), {
      wrapper: createQueryWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(mockData);
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/spending-by-location",
      {
        params: {
          query: {
            startDate: undefined,
            endDate: undefined,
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
    const mockData = { totalCount: 0, grandTotal: 0, items: [] };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(
      () =>
        useSpendingByLocationReport({
          startDate: "2025-01-01",
          endDate: "2025-12-31",
          sortBy: "visits",
          sortDirection: "asc",
          page: 2,
          pageSize: 25,
        }),
      { wrapper: createQueryWrapper() },
    );

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/spending-by-location",
      {
        params: {
          query: {
            startDate: "2025-01-01",
            endDate: "2025-12-31",
            sortBy: "visits",
            sortDirection: "asc",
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

    const { result } = renderHook(() => useSpendingByLocationReport(), {
      wrapper: createQueryWrapper(),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toEqual(apiError);
  });
});

describe("fetchSpendingByLocationReportPage", () => {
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

    const result = await fetchSpendingByLocationReportPage(
      {
        startDate: "2025-01-01",
        endDate: "2025-01-31",
        sortBy: "total",
        sortDirection: "desc",
        page: 3,
        pageSize: 100,
      },
      signal,
    );

    expect(result).toBe(page);
    expect(mockClient.GET).toHaveBeenCalledWith("/api/reports/spending-by-location", {
      params: {
        query: {
          startDate: "2025-01-01",
          endDate: "2025-01-31",
          sortBy: "total",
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

    await expect(fetchSpendingByLocationReportPage({})).rejects.toBe(apiError);
  });
});
