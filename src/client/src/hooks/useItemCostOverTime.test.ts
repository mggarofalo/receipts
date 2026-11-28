import { renderHook, waitFor } from "@testing-library/react";
import { createQueryWrapper } from "@/test/test-utils";
import {
  useItemDescriptions,
  useItemCostOverTime,
} from "./useItemCostOverTime";

vi.mock("@/lib/api-client", () => ({
  client: {
    GET: vi.fn(),
  },
}));

import { client } from "@/lib/api-client";
const mockClient = vi.mocked(client);

describe("useItemDescriptions", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("fetches descriptions when search is at least 2 characters", async () => {
    const mockData = {
      items: [
        { description: "Milk", category: "", occurrences: 10 },
        { description: "Milk Chocolate", category: "", occurrences: 3 },
      ],
    };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(() => useItemDescriptions({ search: "mi" }), {
      wrapper: createQueryWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(mockData);
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/item-descriptions",
      {
        signal: expect.any(AbortSignal),
        params: {
          query: {
            search: "mi",
            limit: undefined,
          },
        },
      },
    );
  });

  it("does not fetch when search is less than 2 characters", () => {
    renderHook(() => useItemDescriptions({ search: "m" }), {
      wrapper: createQueryWrapper(),
    });

    expect(mockClient.GET).not.toHaveBeenCalled();
  });

  it("passes the limit parameter", async () => {
    const mockData = { items: [] };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(
      () =>
        useItemDescriptions({
          search: "da",
          limit: 10,
        }),
      { wrapper: createQueryWrapper() },
    );

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/item-descriptions",
      {
        signal: expect.any(AbortSignal),
        params: {
          query: {
            search: "da",
              limit: 10,
          },
        },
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

    const { result } = renderHook(
      () => useItemDescriptions({ search: "milk" }),
      { wrapper: createQueryWrapper() },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toEqual(apiError);
  });
});

describe("useItemCostOverTime", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("requests a stable category subtree with the selected historical lens", async () => {
    mockClient.GET.mockResolvedValue({
      data: { buckets: [] },
      error: undefined,
      response: {} as Response,
    } as never);
    const { result } = renderHook(
      () =>
        useItemCostOverTime({
          categoryId: "22222222-2222-2222-2222-222222222222",
          categoryView: "currentHierarchy",
          knowledgeCutoff: "2026-01-01T00:00:00.000Z",
          capturedCurrentRevisionId: "33333333-3333-3333-3333-333333333333",
        }),
      { wrapper: createQueryWrapper() },
    );
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/item-cost-over-time",
      {
        signal: expect.any(AbortSignal),
        params: {
          query: expect.objectContaining({
            categoryId: "22222222-2222-2222-2222-222222222222",
            categoryView: "currentHierarchy",
            knowledgeCutoff: "2026-01-01T00:00:00.000Z",
            capturedCurrentRevisionId: "33333333-3333-3333-3333-333333333333",
          }),
        },
      },
    );
  });

  it("fetches cost data when description is provided", async () => {
    const mockData = {
      buckets: [
        { period: "2025-01-15", amount: 3.99 },
        { period: "2025-02-20", amount: 4.29 },
      ],
    };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(
      () => useItemCostOverTime({ description: "Milk" }),
      { wrapper: createQueryWrapper() },
    );

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(mockData);
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/item-cost-over-time",
      {
        signal: expect.any(AbortSignal),
        params: {
          query: {
            description: "Milk",
            startDate: undefined,
            endDate: undefined,
            granularity: undefined,
          },
        },
      },
    );
  });

  it("does not fetch when no item, category id, or normalized description is provided", () => {
    renderHook(() => useItemCostOverTime({}), {
      wrapper: createQueryWrapper(),
    });

    expect(mockClient.GET).not.toHaveBeenCalled();
  });

  it("passes all parameters including date range and granularity", async () => {
    const mockData = { buckets: [{ period: "2025-01", amount: 4.15 }] };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(
      () =>
        useItemCostOverTime({
          description: "Milk",
          startDate: "2025-01-01",
          endDate: "2025-12-31",
          granularity: "monthly",
        }),
      { wrapper: createQueryWrapper() },
    );

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/item-cost-over-time",
      {
        signal: expect.any(AbortSignal),
        params: {
          query: {
            description: "Milk",
            startDate: "2025-01-01",
            endDate: "2025-12-31",
            granularity: "monthly",
          },
        },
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

    const { result } = renderHook(
      () => useItemCostOverTime({ description: "Milk" }),
      { wrapper: createQueryWrapper() },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toEqual(apiError);
  });

  it("fetches cost data when only normalizedDescription is provided", async () => {
    const mockData = { buckets: [{ period: "2025-01", amount: 2.5 }] };
    mockClient.GET.mockResolvedValue({
      data: mockData,
      error: undefined,
      response: {} as Response,
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
    } as any);

    const { result } = renderHook(
      () => useItemCostOverTime({ normalizedDescription: "Organic Milk" }),
      { wrapper: createQueryWrapper() },
    );

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(mockData);
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/reports/item-cost-over-time",
      {
        signal: expect.any(AbortSignal),
        params: {
          query: {
            description: undefined,
            normalizedDescription: "Organic Milk",
            startDate: undefined,
            endDate: undefined,
            granularity: undefined,
          },
        },
      },
    );
  });

  it("does not fetch when description, category, and normalizedDescription are all absent", () => {
    renderHook(
      () => useItemCostOverTime({ normalizedDescription: undefined }),
      {
        wrapper: createQueryWrapper(),
      },
    );

    expect(mockClient.GET).not.toHaveBeenCalled();
  });
});
