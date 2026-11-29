import { useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@/generated/api";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import { client } from "@/lib/api-client";
import { historicalOperationPhase } from "@/lib/historical-operation-state";
import { invalidateDomainChange, queryKeys } from "@/lib/query-invalidation";
import { localErrorPolicy } from "@/lib/request-error-policy";
import { requestTimeout } from "@/lib/request-timeout";

export type RestructurePlan = components["schemas"]["RestructurePlan"];
export type RestructurePreview = components["schemas"]["RestructurePreview"];
export type RestructureApplication =
  components["schemas"]["RestructureApplicationSummary"];
export type RestructureReport = components["schemas"]["RestructureReport"];

// A plan holds thousands of purchases, and the server checks all of them.
const slowRequest = {
  middleware: [...localErrorPolicy.request.middleware, requestTimeout(300_000)],
};
const CHUNK = 100;

export function useRestructureApplications() {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.restructureApplications,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/restructure-plans", {
        ...localErrorPolicy.request,
        params: { query: { offset: 0, limit: 25 } },
        signal,
      });
      if (error) throw error;
      if (!data) throw new Error("Restructures unavailable");
      return data.items;
    },
  });
}

/** Validates a plan and reports what applying it would do. Changes nothing. */
export function useRestructurePreview() {
  return useSessionMutation<RestructurePreview, unknown, RestructurePlan>({
    ...localErrorPolicy.mutation,
    mutationFn: async (plan) => {
      const { data, error } = await client.POST(
        "/api/restructure-plans/preview",
        { ...slowRequest, body: plan },
      );
      if (error) throw error;
      if (!data) throw new Error("Preview unavailable");
      return data;
    },
  });
}

interface RunControl {
  onProgress?: (application: RestructureApplication) => void;
  /** Stops the run between chunks and aborts the request in flight. */
  signal?: AbortSignal;
}

export type RestructureRun =
  | ({ kind: "apply"; applicationId: string; plan: RestructurePlan } & RunControl)
  | ({ kind: "resume" | "undo"; id: string } & RunControl);

/**
 * Applies, resumes or undoes a restructure, one chunk of purchases per request, until it is done.
 * An interrupted run is resumable: the server keeps every committed chunk.
 */
export function useRestructureRun() {
  const queryClient = useQueryClient();
  return useSessionMutation<RestructureApplication, unknown, RestructureRun>({
    ...localErrorPolicy.mutation,
    mutationFn: async (run) => {
      const { signal } = run;
      let current: RestructureApplication;
      if (run.kind === "apply") {
        const { data, error } = await client.POST("/api/restructure-plans", {
          ...slowRequest,
          body: { applicationId: run.applicationId, plan: run.plan },
          signal,
        });
        if (error) throw error;
        if (!data) throw new Error("Restructure unavailable");
        current = data;
        run.onProgress?.(current);
      } else {
        const { data, error } = await client.GET("/api/restructure-plans/{id}", {
          ...localErrorPolicy.request,
          params: { path: { id: run.id } },
          signal,
        });
        if (error) throw error;
        if (!data) throw new Error("Restructure unavailable");
        current = data;
      }
      const undo = run.kind === "undo";
      const path = undo
        ? ("/api/restructure-plans/{id}/undo" as const)
        : ("/api/restructure-plans/{id}/apply" as const);
      let posted = false;
      while (undo ? undoNeedsChunk(current, posted) : applyNeedsChunk(current)) {
        signal?.throwIfAborted();
        const { data, error } = await client.POST(path, {
          ...slowRequest,
          params: { path: { id: current.id } },
          body: { limit: CHUNK },
          signal,
        });
        if (error) throw error;
        if (!data) throw new Error("Restructure unavailable");
        current = data;
        posted = true;
        run.onProgress?.(current);
      }
      return current;
    },
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.restructureApplications });
      invalidateDomainChange(queryClient, "taxonomy");
      invalidateDomainChange(queryClient, "receipt-item");
      invalidateDomainChange(queryClient, "envelope");
      invalidateDomainChange(queryClient, "occasion");
    },
  });
}

// A cancelled, completed or undone run stays as it is; only undo continues from there.
function applyNeedsChunk(application: RestructureApplication) {
  return historicalOperationPhase(application.state).next === "apply";
}

/**
 * `posted` is false only for the state read before the first chunk. After a chunk the server has
 * begun undoing, so anything short of undoing or undone would repeat forever.
 */
function undoNeedsChunk(application: RestructureApplication, posted: boolean): boolean {
  switch (application.state) {
    case "undoing":
      return true;
    case "undone":
      // Undone purchases with no undoneAt: the server stopped before putting the tree back.
      return !posted && application.undoneAt === null;
    case "preview":
    case "applying":
    case "completed":
    case "cancelled":
      if (posted) {
        throw new Error(
          `Undo left this restructure ${application.state}. Refresh the list and try again.`,
        );
      }
      return true;
  }
}
