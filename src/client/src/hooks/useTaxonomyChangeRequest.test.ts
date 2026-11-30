import { createElement, type ReactNode } from "react";
import { act, renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { components } from "@/generated/api";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import type { TaxonomyChangeRequest } from "./useTaxonomyChange";
import { useTaxonomyChangeRequest } from "./useTaxonomyChangeRequest";

vi.mock("@/lib/api-client", () => ({ client: mockClient }));

type Revision = components["schemas"]["TaxonomyRevisionResponse"];

function revision(id: string): Revision {
  return {
    id,
    sequence: 1,
    previousRevisionId: null,
    recordedAt: "2026-11-27T12:00:00Z",
    actor: "admin",
    reason: "Change",
    operationId: `op-${id}`,
    affectedCount: 1,
    nodes: [{ id: "food", name: "Food", archived: false }],
  };
}

let counter = 0;
function request(): TaxonomyChangeRequest {
  counter += 1;
  return {
    expectedRevisionId: "rev-1",
    operationId: `op-${counter}`,
    reason: "Add a category",
    changes: [
      { kind: "create", categoryId: "food", name: "Food", parentId: null },
    ],
  };
}

function fail(error: unknown) {
  mockClient.POST.mockResolvedValueOnce({
    data: undefined,
    error,
    response: new Response(null, {
      status: (error as { status?: number }).status ?? 500,
    }),
  });
}

function succeed(saved: Revision) {
  mockClient.POST.mockResolvedValueOnce({
    data: saved,
    error: undefined,
    response: new Response(null, { status: 200 }),
  });
}

const sentBodies = () =>
  mockClient.POST.mock.calls.map(
    ([, options]) => (options as { body: TaxonomyChangeRequest }).body,
  );

let cache: QueryClient;
function wrapper({ children }: { children: ReactNode }) {
  return createElement(QueryClientProvider, { client: cache }, children);
}

function setup(refetch: () => Promise<Revision> = vi.fn()) {
  const onSaved = vi.fn();
  const onRefreshed = vi.fn();
  const hook = renderHook(
    () => useTaxonomyChangeRequest({ refetch, onSaved, onRefreshed }),
    { wrapper },
  );
  return { ...hook, onSaved, onRefreshed };
}

beforeEach(() => {
  resetMockClient();
  counter = 0;
  cache = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
});

describe("useTaxonomyChangeRequest", () => {
  it("saves a built request and reports it with the saved revision", async () => {
    const saved = revision("rev-2");
    succeed(saved);
    const { result, onSaved } = setup();

    act(() => result.current.submit(request));

    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
    expect(onSaved).toHaveBeenCalledWith(saved, sentBodies()[0]);
    expect(result.current.state).toEqual({ kind: "editing" });
  });

  it("resends the identical request after an uncertain failure without building again", async () => {
    mockClient.POST.mockRejectedValueOnce(new TypeError("Failed to fetch"));
    succeed(revision("rev-2"));
    const build = vi.fn(request);
    const { result, onSaved } = setup();

    act(() => result.current.submit(build));
    await waitFor(() => expect(result.current.state.kind).toBe("retryable"));
    act(() => result.current.submit(build));

    await waitFor(() => expect(onSaved).toHaveBeenCalled());
    expect(build).toHaveBeenCalledTimes(1);
    expect(sentBodies()).toHaveLength(2);
    expect(sentBodies()[1]).toEqual(sentBodies()[0]);
  });

  it("builds a new request after a rejection", async () => {
    fail({ status: 400, detail: "Name is required." });
    succeed(revision("rev-2"));
    const build = vi.fn(request);
    const { result, onSaved } = setup();

    act(() => result.current.submit(build));
    await waitFor(() => expect(result.current.state.kind).toBe("rejected"));
    act(() => result.current.submit(build));

    await waitFor(() => expect(onSaved).toHaveBeenCalled());
    expect(build).toHaveBeenCalledTimes(2);
    expect(sentBodies()[1].operationId).not.toBe(sentBodies()[0].operationId);
  });

  it("blocks submit after a conflict until a refresh succeeds", async () => {
    fail({ status: 409, detail: "The tree changed." });
    const latest = revision("rev-3");
    const refetch = vi.fn().mockResolvedValue(latest);
    const { result, onRefreshed } = setup(refetch);

    act(() => result.current.submit(request));
    await waitFor(() =>
      expect(result.current.state).toMatchObject({
        kind: "conflict",
        refresh: "idle",
      }),
    );
    act(() => result.current.submit(request));
    expect(mockClient.POST).toHaveBeenCalledTimes(1);

    await act(() => result.current.refresh());

    expect(refetch).toHaveBeenCalledTimes(1);
    expect(onRefreshed).toHaveBeenCalledWith(latest);
    expect(result.current.state).toEqual({ kind: "editing" });

    succeed(revision("rev-4"));
    act(() => result.current.submit(request));
    await waitFor(() => expect(mockClient.POST).toHaveBeenCalledTimes(2));
  });

  it("stays in conflict with a failed refresh when the refetch fails", async () => {
    fail({ status: 409, detail: "The tree changed." });
    const refetch = vi.fn().mockRejectedValue(new TypeError("offline"));
    const { result, onRefreshed } = setup(refetch);

    act(() => result.current.submit(request));
    await waitFor(() => expect(result.current.state.kind).toBe("conflict"));
    await act(() => result.current.refresh());

    expect(result.current.state).toMatchObject({
      kind: "conflict",
      refresh: "failed",
      error: { status: 409 },
    });
    expect(onRefreshed).not.toHaveBeenCalled();
  });

  it("returns to editing when the draft is discarded after a failure", async () => {
    mockClient.POST.mockRejectedValueOnce(new TypeError("Failed to fetch"));
    succeed(revision("rev-2"));
    const build = vi.fn(request);
    const { result, onSaved } = setup();

    act(() => result.current.submit(build));
    await waitFor(() => expect(result.current.state.kind).toBe("retryable"));
    act(() => result.current.discard());

    expect(result.current.state).toEqual({ kind: "editing" });
    act(() => result.current.submit(build));
    await waitFor(() => expect(onSaved).toHaveBeenCalled());
    expect(build).toHaveBeenCalledTimes(2);
    expect(sentBodies()[1].operationId).not.toBe(sentBodies()[0].operationId);
  });

  it("keeps a conflict when the draft is discarded until a refresh succeeds", async () => {
    fail({ status: 409, detail: "The tree changed." });
    const refetch = vi.fn().mockResolvedValue(revision("rev-3"));
    const build = vi.fn(request);
    const { result } = setup(refetch);

    act(() => result.current.submit(build));
    await waitFor(() => expect(result.current.state.kind).toBe("conflict"));
    act(() => result.current.discard());

    expect(result.current.state).toMatchObject({
      kind: "conflict",
      refresh: "idle",
      error: { status: 409 },
    });
    act(() => result.current.submit(build));
    expect(build).toHaveBeenCalledTimes(1);
    expect(mockClient.POST).toHaveBeenCalledTimes(1);

    await act(() => result.current.refresh());
    expect(result.current.state).toEqual({ kind: "editing" });

    succeed(revision("rev-4"));
    act(() => result.current.submit(build));
    await waitFor(() => expect(mockClient.POST).toHaveBeenCalledTimes(2));
    expect(build).toHaveBeenCalledTimes(2);
    expect(sentBodies()[1].operationId).not.toBe(sentBodies()[0].operationId);
  });

  it("does not let a discard during a refresh supersede it", async () => {
    fail({ status: 409, detail: "The tree changed." });
    let resolveRefetch!: (latest: Revision) => void;
    const refetch = vi.fn(
      () =>
        new Promise<Revision>((r) => {
          resolveRefetch = r;
        }),
    );
    const { result, onRefreshed } = setup(refetch);

    act(() => result.current.submit(request));
    await waitFor(() => expect(result.current.state.kind).toBe("conflict"));
    let refreshing!: Promise<void>;
    act(() => {
      refreshing = result.current.refresh();
    });
    expect(result.current.state).toMatchObject({
      kind: "conflict",
      refresh: "refreshing",
    });
    act(() => result.current.discard());
    expect(result.current.state).toMatchObject({
      kind: "conflict",
      refresh: "refreshing",
    });

    const latest = revision("rev-3");
    await act(async () => {
      resolveRefetch(latest);
      await refreshing;
    });
    expect(onRefreshed).toHaveBeenCalledWith(latest);
    expect(result.current.state).toEqual({ kind: "editing" });
  });

  it("ignores submit while a request is saving", async () => {
    let resolve!: (value: unknown) => void;
    mockClient.POST.mockReturnValueOnce(
      new Promise((r) => {
        resolve = r;
      }),
    );
    const build = vi.fn(request);
    const { result, onSaved } = setup();

    act(() => result.current.submit(build));
    expect(result.current.state.kind).toBe("saving");
    act(() => result.current.submit(build));

    expect(build).toHaveBeenCalledTimes(1);
    await act(async () => {
      resolve({
        data: revision("rev-2"),
        error: undefined,
        response: new Response(null, { status: 200 }),
      });
    });
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
    expect(mockClient.POST).toHaveBeenCalledTimes(1);
  });
});
