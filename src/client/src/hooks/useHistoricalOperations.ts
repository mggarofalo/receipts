import { useQuery } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import type { components } from "@/generated/api";
import { localErrorPolicy, failFastOffline } from "@/lib/request-error-policy";
import { queryKeys } from "@/lib/query-invalidation";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import {
  ACTIVE_OPERATION_POLL_MS,
  historicalOperationPhase,
} from "@/lib/historical-operation-state";
import { firstLoadRecoveryInterval } from "@/lib/first-load-recovery";

type S = components["schemas"];

// Historical-reclassification consumers render their own errors inline, so
// every read and write here uses the local presentation policy. Writes throw
// the normalised problem and resolve with the response body; callers keep
// their own missing-body wording and their cache steps.

export interface HistoricalGroupFilters {
  offset: number;
  q: string;
  state: string;
  disposition: S["HistoricalDispositionFilter"];
  sort: "mostPurchases" | "largestAmount";
}

export function useHistoricalGroups({
  offset,
  q,
  state,
  disposition,
  sort,
}: HistoricalGroupFilters) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.historicalGroupPage(
      offset,
      q,
      state,
      disposition,
      sort,
    ),
    queryFn: async ({ signal }) => {
      const { data, error: requestError } = await client.GET(
        "/api/historical-reclassifications/groups",
        {
          ...localErrorPolicy.request,
          signal,
          params: {
            query: {
              offset,
              limit: 25,
              q: q || undefined,
              conflictsOnly: state === "Conflict" || undefined,
              migratedBroadOnly: state === "Broad" || undefined,
              unresolvedOnly: state === "Unresolved" || undefined,
              unassignedOnly: state === "Unassigned" || undefined,
              dispositionFilter: disposition,
              sort,
              impactCurrency: "USD",
            },
          },
        },
      );
      if (requestError) throw requestError;
      if (!data) throw new Error("Groups unavailable");
      return data;
    },
  });
}

export function useHistoricalOperations() {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.historicalOperations,
    queryFn: async ({ signal }) => {
      const { data, error: requestError } = await client.GET(
        "/api/historical-reclassifications",
        {
          ...localErrorPolicy.request,
          signal,
          params: { query: { offset: 0, limit: 20 } },
        },
      );
      if (requestError) throw requestError;
      if (!data) throw new Error("Operations unavailable");
      return data;
    },
  });
}

export function useHistoricalOperation(operationId: string | null) {
  return useQuery<S["HistoricalProgress"]>({
    ...localErrorPolicy.query,
    queryKey: queryKeys.historicalOperation(operationId),
    enabled: !!operationId,
    // Background workers and other tabs advance an active operation; a settled one waits for a decision here.
    refetchInterval: (query) => {
      if (!query.state.data) return firstLoadRecoveryInterval(query.state);
      return historicalOperationPhase(query.state.data.state).active
        ? ACTIVE_OPERATION_POLL_MS
        : false;
    },
    queryFn: async ({ signal }) => {
      const { data, error: requestError } = await client.GET(
        "/api/historical-reclassifications/{id}",
        {
          ...localErrorPolicy.request,
          signal,
          params: { path: { id: operationId! } },
        },
      );
      if (requestError) throw requestError;
      if (!data) throw new Error("Operation unavailable");
      return data;
    },
  });
}

export function useHistoricalOperationSummary(operationId: string | null) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.historicalOperationSummary(operationId),
    enabled: !!operationId,
    queryFn: async ({ signal }) => {
      const { data, error: requestError } = await client.GET(
        "/api/historical-reclassifications/{id}/summary",
        {
          ...localErrorPolicy.request,
          signal,
          params: { path: { id: operationId! } },
        },
      );
      if (requestError) throw requestError;
      if (!data) throw new Error("Captured choices unavailable");
      return data;
    },
  });
}

export function useHistoricalOperationItems(
  operationId: string | null,
  offset: number | string,
) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.historicalOperationItemsPage(operationId, offset),
    enabled: !!operationId,
    queryFn: async ({ signal }) => {
      const { data, error: requestError } = await client.GET(
        "/api/historical-reclassifications/{id}/items",
        {
          ...localErrorPolicy.request,
          signal,
          params: {
            path: { id: operationId! },
            query: { offset, limit: 100 },
          },
        },
      );
      if (requestError) throw requestError;
      if (!data) throw new Error("Items unavailable");
      return data;
    },
  });
}

export function useAutomaticClassificationActivity(
  userId: string | undefined,
  offset: number,
  open: boolean,
) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.historicalAutomaticActivityPage(userId, offset),
    enabled: open,
    refetchInterval: open ? 10000 : false,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/historical-reclassifications/activity",
        {
          ...localErrorPolicy.request,
          params: { query: { offset, limit: 10 } },
          signal,
        },
      );
      if (error) throw error;
      if (!data) throw new Error("Activity unavailable");
      return data;
    },
  });
}

export function useSetHistoricalDisposition() {
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    mutationFn: async (body: S["HistoricalDispositionRequest"]) => {
      const { data, error } = await client.PUT(
        "/api/historical-reclassifications/groups/disposition",
        { ...localErrorPolicy.request, body },
      );
      if (error) throw error;
      return data;
    },
  });
}

export function usePreviewHistoricalReclassification() {
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    mutationFn: async (body: S["HistoricalPreviewBody"]) => {
      const { data, error } = await client.POST(
        "/api/historical-reclassifications",
        { ...localErrorPolicy.request, body },
      );
      if (error) throw error;
      return data;
    },
  });
}

export function useApplyHistoricalOperation() {
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    mutationFn: async (id: string) => {
      const { data, error } = await client.POST(
        "/api/historical-reclassifications/{id}/apply",
        {
          ...localErrorPolicy.request,
          params: { path: { id } },
          body: { limit: 100 },
        },
      );
      if (error) throw error;
      return data;
    },
  });
}

export function useCancelHistoricalOperation() {
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    mutationFn: async (id: string) => {
      const { data, error } = await client.POST(
        "/api/historical-reclassifications/{id}/cancel",
        {
          ...localErrorPolicy.request,
          params: { path: { id } },
        },
      );
      if (error) throw error;
      return data;
    },
  });
}

/** One undo batch; callers replay the same body until the operation is undone. */
export function useUndoHistoricalOperation() {
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    mutationFn: async ({
      id,
      body,
    }: {
      id: string;
      body: S["HistoricalUndoBody"];
    }) => {
      const { data, error } = await client.POST(
        "/api/historical-reclassifications/{id}/undo",
        {
          ...localErrorPolicy.request,
          params: { path: { id } },
          body,
        },
      );
      if (error) throw error;
      return data;
    },
  });
}
