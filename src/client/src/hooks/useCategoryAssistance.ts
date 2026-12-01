import { useQuery, useQueryClient } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import type { components } from "@/generated/api";
import { localErrorPolicy, failFastOffline } from "@/lib/request-error-policy";
import { queryKeys } from "@/lib/query-invalidation";
import { firstLoadRecoveryInterval } from "@/lib/first-load-recovery";
import { useSessionMutation } from "@/hooks/useSessionMutation";

type S = components["schemas"];
type ReviewFilter = S["CategoryAssistanceReviewPreference"]["state"] | "all";

// Every category-assistance consumer renders its own unavailable/retry state
// and its own write outcome, so reads and writes use the local policy. Writes
// whose callers branch on the HTTP status resolve with the raw result.

/**
 * Category-assistance capability, shared by every consumer in the session.
 * Each consumer renders its own unavailable/retry state, so the read is local.
 */
export function useCategoryAssistanceStatus(options?: {
  refetchInterval?: number;
}) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.categoryAssistanceStatus,
    refetchInterval: options?.refetchInterval,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/category-assistance/status",
        { ...localErrorPolicy.request, signal },
      );
      if (error) throw error;
      if (!data) throw new Error("Assistance status unavailable");
      return data;
    },
  });
}

export function useCategoryAssistanceSettings() {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.categoryAssistanceSettings,
    queryFn: async ({ signal }) => {
      const result = await client.GET("/api/category-assistance/settings", {
        ...localErrorPolicy.request,
        signal,
      });
      if (result.error) throw result.error;
      if (!result.data) throw new Error("Settings unavailable");
      return result.data;
    },
  });
}

export function useCategoryAssistanceActivity(enabled: boolean) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.categoryAssistanceActivity,
    enabled,
    queryFn: async ({ signal }) => {
      const result = await client.GET("/api/category-assistance/activity", {
        ...localErrorPolicy.request,
        signal,
      });
      if (result.error) throw result.error;
      if (!result.data) throw new Error("Activity unavailable");
      return result.data;
    },
  });
}

/** Resolves with the raw result: a 409 is a revision conflict the caller resolves. */
export function useSaveCategoryAssistanceSettings() {
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    mutationFn: (body: S["CategoryAssistanceSettingsRequest"]) =>
      client.PUT("/api/category-assistance/settings", {
        ...localErrorPolicy.request,
        body,
      }),
  });
}

export function useCategoryAssistanceSuggestions({
  userId,
  review,
  offset,
  enabled,
}: {
  userId: string | undefined;
  review: ReviewFilter;
  offset: number;
  enabled: boolean;
}) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.categoryAssistanceSuggestionList(
      userId,
      review,
      offset,
    ),
    enabled,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/category-assistance/suggestions",
        {
          ...localErrorPolicy.request,
          params: { query: { offset, limit: 25, review } },
          signal,
        },
      );
      if (error) throw error;
      if (!data) throw new Error("Suggestions unavailable");
      return data;
    },
  });
}

export function useCategoryAssistanceSuggestion(
  attemptId: string | null,
  userId: string | undefined,
  enabled: boolean,
) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.categoryAssistanceSuggestionFor(attemptId, userId),
    enabled,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/category-assistance/suggestions/{attemptId}",
        {
          ...localErrorPolicy.request,
          params: { path: { attemptId: attemptId! } },
          signal,
        },
      );
      if (error) throw error;
      if (!data) throw new Error("Suggestion unavailable");
      return data;
    },
  });
}

export function useSuggestionReviewPreference(
  attemptId: string,
  userId: string | undefined,
  enabled: boolean,
) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.categoryAssistanceReviewPreference(attemptId, userId),
    enabled,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/category-assistance/suggestions/{attemptId}/review-preference",
        {
          ...localErrorPolicy.request,
          params: { path: { attemptId } },
          signal,
        },
      );
      if (error) throw error;
      if (!data) throw new Error("Review preference unavailable");
      return data;
    },
  });
}

export function useSuggestionEligibleItems(
  attemptId: string,
  userId: string | undefined,
  offset: number,
  enabled: boolean,
) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.categoryAssistanceItemsPage(attemptId, userId, offset),
    enabled,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/category-assistance/suggestions/{attemptId}/items",
        {
          ...localErrorPolicy.request,
          params: {
            path: { attemptId },
            query: { offset, limit: 100 },
          },
          signal,
        },
      );
      if (error) throw error;
      if (!data) throw new Error("Eligible items unavailable");
      return data;
    },
  });
}

/** Resolves with the raw result: a 409 marks the caller's review stale. */
export function useSaveSuggestionReviewPreference(attemptId: string) {
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    mutationFn: (body: S["CategoryAssistanceReviewPreferenceRequest"]) =>
      client.PUT(
        "/api/category-assistance/suggestions/{attemptId}/review-preference",
        {
          ...localErrorPolicy.request,
          params: { path: { attemptId } },
          body,
        },
      ),
  });
}

export type SuggestionDecision =
  | { kind: "accept"; body: S["CategoryAssistanceDecisionRequest"] }
  | { kind: "dismiss"; body: { operationId: string } };

/** Resolves with the raw result: a 409 marks the caller's suggestion stale. */
export function useDecideSuggestion(attemptId: string) {
  const queryClient = useQueryClient();
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    // Any decision, even a refused one, may change a historical request's group states.
    onSettled: () =>
      queryClient.invalidateQueries({
        queryKey: queryKeys.historicalAssistanceRequestPrefix,
      }),
    mutationFn: (decision: SuggestionDecision) =>
      decision.kind === "accept"
        ? client.POST(
            "/api/category-assistance/suggestions/{attemptId}/accept",
            {
              ...localErrorPolicy.request,
              params: { path: { attemptId } },
              body: decision.body,
            },
          )
        : client.POST(
            "/api/category-assistance/suggestions/{attemptId}/dismiss",
            {
              ...localErrorPolicy.request,
              params: { path: { attemptId } },
              body: decision.body,
            },
          ),
  });
}

export function useHistoricalAssistanceRequests(
  actor: string,
  enabled: (query: {
    state: { data?: S["CategoryAssistanceHistoricalPage"] };
  }) => boolean,
) {
  return useQuery<S["CategoryAssistanceHistoricalPage"]>({
    ...localErrorPolicy.query,
    queryKey: queryKeys.historicalAssistanceRequests(actor),
    enabled,
    refetchInterval: 15_000,
    queryFn: async ({ signal }) => {
      const result = await client.GET(
        "/api/category-assistance/historical-requests",
        {
          ...localErrorPolicy.request,
          signal,
          params: { query: { offset: 0, limit: 25 } },
        },
      );
      if (result.error) throw result.error;
      if (!result.data) throw new Error("Response unavailable");
      return result.data;
    },
  });
}

async function fetchHistoricalAssistanceRequest(
  operationId: string,
  signal: AbortSignal,
) {
  const result = await client.GET(
    "/api/category-assistance/historical-requests/{operationId}",
    {
      ...localErrorPolicy.request,
      signal,
      params: { path: { operationId } },
    },
  );
  if (result.error) throw result.error;
  if (!result.data) throw new Error("Response unavailable");
  return result.data;
}

/**
 * Reconciles a saved request directly: it may have fallen outside the recent
 * page, or the browser may have lost the successful POST response. `reconcile`
 * runs with each received progress and returns any storage error to show.
 */
export function useHistoricalAssistanceRecovery(
  actor: string,
  operationId: string | undefined,
  enabled: boolean,
  reconcile: (
    progress: S["CategoryAssistanceHistoricalProgress"],
  ) => string | undefined,
) {
  return useQuery<{
    progress: S["CategoryAssistanceHistoricalProgress"];
    storageError?: string;
  }>({
    ...localErrorPolicy.query,
    queryKey: queryKeys.historicalAssistanceRecovery(actor, operationId),
    enabled,
    refetchInterval: (query) => (query.state.data ? false : 5_000),
    queryFn: async ({ signal }) => {
      const progress = await fetchHistoricalAssistanceRequest(
        operationId!,
        signal,
      );
      return { progress, storageError: reconcile(progress) };
    },
  });
}

/**
 * Attempt states nothing on the server moves without a person: a decision, a settings change or a
 * new save. `indeterminate` is never resent (CategoryAssistanceDispatcher). `suggested` and
 * `applied` are not here because CategoryAssistanceWorker's 30s pass runs the auto-writer, which
 * moves them between each other. An unknown state keeps polling.
 */
const settledAttemptStates = new Set([
  "abstained",
  "accepted",
  "dismissed",
  "stale",
  "failed",
  "indeterminate",
]);

/**
 * A pending request is still dispatching. A finished one polls slowly while the auto-writer may
 * still apply or revert one of its suggestions; decisions made here invalidate it directly.
 */
function requestPollInterval(
  progress: S["CategoryAssistanceHistoricalProgress"],
): number | false {
  switch (progress.state) {
    case "pending":
      return 5_000;
    case "ready":
    case "partial":
    case "failed":
      return progress.groups.every((group) =>
        group.states.every((state) => settledAttemptStates.has(state)),
      )
        ? false
        : 15_000;
  }
}

export function useHistoricalAssistanceRequest(
  actor: string,
  operationId: string | undefined,
  enabled: boolean,
) {
  return useQuery<S["CategoryAssistanceHistoricalProgress"]>({
    ...localErrorPolicy.query,
    queryKey: queryKeys.historicalAssistanceRequest(actor, operationId),
    enabled,
    refetchInterval: (query) =>
      query.state.data
        ? requestPollInterval(query.state.data)
        : firstLoadRecoveryInterval(query.state),
    queryFn: ({ signal }) =>
      fetchHistoricalAssistanceRequest(operationId!, signal),
  });
}

/** Resolves with the raw result: the caller classifies rejections by status. */
export function useRequestHistoricalAssistance() {
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    ...failFastOffline,
    mutationFn: (body: S["CategoryAssistanceHistoricalRequest"]) =>
      client.POST("/api/category-assistance/historical-requests", {
        ...localErrorPolicy.request,
        body,
      }),
  });
}
