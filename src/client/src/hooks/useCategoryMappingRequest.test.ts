import { createElement, type ReactNode } from "react";
import { act, renderHook, waitFor } from "@testing-library/react";
import {
  QueryClient,
  QueryClientProvider,
  type MutationObserver,
} from "@tanstack/react-query";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import type { MappingChange } from "./useCategoryMapping";
import { useCategoryMappingRequest } from "./useCategoryMappingRequest";

vi.mock("@/lib/api-client", () => ({ client: mockClient }));

const source = { location: "Shop", description: "Milk", itemCode: null };

const change: MappingChange = {
  source,
  sourceFingerprint: "fingerprint",
  expectedMappingRevisionId: null,
  expectedTaxonomyRevisionId: "taxonomy-1",
  category: { id: "food" },
  operationId: "operation-1",
  reason: "Remember category",
};

const savedRevision = {
  id: "mapping-2",
  previousRevisionId: null,
  source,
  sourceFingerprint: "fingerprint",
  category: null,
  taxonomyRevisionId: "taxonomy-1",
  semanticFingerprint: null,
  actor: "admin",
  operationId: "operation-1",
};

type Outcome = { data?: unknown; error?: unknown; response: Response };

const ok = (data: unknown): Outcome => ({
  data,
  error: undefined,
  response: new Response(null, { status: 200 }),
});
const problem = (status: number): Outcome => ({
  data: undefined,
  error: { status, title: "Failed", detail: `Status ${status}` },
  response: new Response(null, { status }),
});

/** Answers inspections, and hands each change POST to `onChange`. */
function routePost(onChange: () => Promise<Outcome>) {
  mockClient.POST.mockImplementation(async (path: string) =>
    path === "/api/category-mappings/changes"
      ? onChange()
      : ok({ source, mapping: null }),
  );
}

const changeBodies = () =>
  mockClient.POST.mock.calls
    .filter(([path]) => path === "/api/category-mappings/changes")
    .map(([, options]) => (options as { body: MappingChange }).body);

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

let cache: QueryClient;
function wrapper({ children }: { children: ReactNode }) {
  return createElement(QueryClientProvider, { client: cache }, children);
}

function setup() {
  const onSaved = vi.fn();
  const hook = renderHook(
    () => useCategoryMappingRequest(source, { onSaved }),
    { wrapper },
  );
  return { ...hook, onSaved };
}

beforeEach(() => {
  resetMockClient();
  cache = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
});

describe("useCategoryMappingRequest", () => {
  it("moves from saving to saved and reports the save once", async () => {
    routePost(async () => ok(savedRevision));
    const { result, onSaved } = setup();

    act(() => result.current.send(change));
    expect(result.current.state).toEqual({ kind: "saving", request: change });

    await waitFor(() =>
      expect(result.current.state).toEqual({ kind: "saved" }),
    );
    expect(onSaved).toHaveBeenCalledTimes(1);
    expect(changeBodies()).toEqual([change]);
  });

  it.each([
    [
      "a network failure",
      "retryable",
      () => Promise.reject(new TypeError("Failed to fetch")),
    ],
    ["a server error", "retryable", async () => problem(503)],
    ["a conflict", "conflict", async () => problem(409)],
    ["a rejection", "rejected", async () => problem(422)],
  ] as const)(
    "keeps the exact request after %s and classifies it as %s",
    async (_name, failure, respond) => {
      routePost(respond);
      const { result, onSaved } = setup();

      act(() => result.current.send(change));

      await waitFor(() => expect(result.current.state.kind).toBe("failed"));
      expect(result.current.state).toMatchObject({
        kind: "failed",
        request: change,
        failure,
      });
      expect(onSaved).not.toHaveBeenCalled();
    },
  );

  it("resends a retryable failure with an identical body", async () => {
    let attempt = 0;
    routePost(async () => (++attempt === 1 ? problem(503) : ok(savedRevision)));
    const { result, onSaved } = setup();

    act(() => result.current.send(change));
    await waitFor(() => expect(result.current.state.kind).toBe("failed"));
    const state = result.current.state;
    if (state.kind !== "failed") throw new Error("expected a failed request");
    act(() => result.current.send(state.request));

    await waitFor(() =>
      expect(result.current.state).toEqual({ kind: "saved" }),
    );
    expect(onSaved).toHaveBeenCalledTimes(1);
    expect(changeBodies()).toHaveLength(2);
    expect(changeBodies()[1]).toEqual(changeBodies()[0]);
  });

  describe("when the mutation observer is reset while the request is in flight", () => {
    /** Sends the change, then resets its observer behind the hook's back. */
    async function sendAndResetObserver(
      result: ReturnType<typeof setup>["result"],
    ) {
      let observer: MutationObserver<unknown, unknown, unknown> | undefined;
      const unsubscribe = cache.getMutationCache().subscribe((event) => {
        if (event.type === "observerAdded")
          observer = event.observer as typeof observer;
      });
      act(() => result.current.send(change));
      await waitFor(() => expect(observer).toBeDefined());
      unsubscribe();
      act(() => observer!.reset());
      expect(result.current.state).toEqual({ kind: "saving", request: change });
    }

    it("still reaches saved when the request succeeds", async () => {
      const pending = deferred<Outcome>();
      routePost(() => pending.promise);
      const { result, onSaved } = setup();
      await sendAndResetObserver(result);

      await act(async () => pending.resolve(ok(savedRevision)));

      await waitFor(() =>
        expect(result.current.state).toEqual({ kind: "saved" }),
      );
      expect(onSaved).toHaveBeenCalledTimes(1);
    });

    it("still reaches failed when the request fails", async () => {
      const pending = deferred<Outcome>();
      routePost(() => pending.promise);
      const { result, onSaved } = setup();
      await sendAndResetObserver(result);

      await act(async () => pending.reject(new TypeError("Failed to fetch")));

      await waitFor(() => expect(result.current.state.kind).toBe("failed"));
      expect(result.current.state).toMatchObject({
        request: change,
        failure: "retryable",
      });
      expect(onSaved).not.toHaveBeenCalled();
    });
  });

  it("does not clear a request in flight", async () => {
    const pending = deferred<Outcome>();
    routePost(() => pending.promise);
    const { result } = setup();

    act(() => result.current.send(change));
    act(() => result.current.clear());
    expect(result.current.state).toEqual({ kind: "saving", request: change });

    await act(async () => pending.resolve(ok(savedRevision)));
    await waitFor(() =>
      expect(result.current.state).toEqual({ kind: "saved" }),
    );
  });

  it("does not clear a request in flight through a clear captured before sending", async () => {
    const pending = deferred<Outcome>();
    routePost(() => pending.promise);
    const { result, onSaved } = setup();
    const staleClear = result.current.clear;

    act(() => result.current.send(change));
    act(() => staleClear());
    expect(result.current.state).toEqual({ kind: "saving", request: change });

    await act(async () => pending.resolve(ok(savedRevision)));
    await waitFor(() =>
      expect(result.current.state).toEqual({ kind: "saved" }),
    );
    expect(onSaved).toHaveBeenCalledTimes(1);
  });

  it.each([
    ["failed", async () => problem(409)],
    ["saved", async () => ok(savedRevision)],
  ] as const)("clears a %s request back to idle", async (kind, respond) => {
    routePost(respond);
    const { result } = setup();

    act(() => result.current.send(change));
    await waitFor(() => expect(result.current.state.kind).toBe(kind));
    act(() => result.current.clear());

    expect(result.current.state).toEqual({ kind: "idle" });
  });

  it("acknowledges a saved request back to idle", async () => {
    routePost(async () => ok(savedRevision));
    const { result } = setup();

    act(() => result.current.send(change));
    await waitFor(() =>
      expect(result.current.state).toEqual({ kind: "saved" }),
    );
    act(() => result.current.acknowledgeSaved());

    expect(result.current.state).toEqual({ kind: "idle" });
  });

  it("leaves a failed request in place when acknowledging a save", async () => {
    routePost(async () => problem(422));
    const { result } = setup();

    act(() => result.current.send(change));
    await waitFor(() => expect(result.current.state.kind).toBe("failed"));
    const failed = result.current.state;
    act(() => result.current.acknowledgeSaved());

    expect(result.current.state).toBe(failed);
  });
});
