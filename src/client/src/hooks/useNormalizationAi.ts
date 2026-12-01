import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import { client } from "@/lib/api-client";
import type { components } from "@/generated/api";
import { queryKeys } from "@/lib/query-invalidation";
import { isAiRunInProgress } from "@/lib/normalization-ai-run-state";

export type AiRun = components["schemas"]["NormalizationAiRunResponse"];
export function useAiConnection() {
  return useQuery({
    queryKey: queryKeys.normalizationAiConnection,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/normalization-ai/connection",
        { signal },
      );
      if (error) throw error;
      return data!;
    },
    retry: false,
    refetchInterval: (query) => (query.state.data?.busy ? 2000 : false),
  });
}
export function useAiRuns(enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.normalizationAiRuns,
    enabled,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/normalization-ai/runs", {
        signal,
      });
      if (error) throw error;
      return data!;
    },
    refetchInterval: (query) =>
      query.state.data?.some((run) => isAiRunInProgress(run.state))
        ? 2000
        : false,
  });
}
export function useAiRun(id: string | null, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.normalizationAiRun(id),
    enabled: enabled && !!id,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/normalization-ai/runs/{id}",
        { signal, params: { path: { id: id! } } },
      );
      if (error) throw error;
      return data!;
    },
    refetchInterval: (query) =>
      isAiRunInProgress(query.state.data?.state) ? 1500 : false,
  });
}
export function useAiActions(onRunCreated?: (run: AiRun) => void) {
  const cache = useQueryClient();
  const invalidate = () =>
    cache.invalidateQueries({ queryKey: queryKeys.normalizationAi });
  const cancel = useSessionMutation({
    mutationFn: async (id: string) => {
      const { data, error } = await client.POST(
        "/api/normalization-ai/runs/{id}/cancel",
        { params: { path: { id } } },
      );
      if (error) throw error;
      return data!;
    },
    onSuccess: invalidate,
  });
  const retry = useSessionMutation({
    mutationFn: async ({
      id,
      clientRequestId,
    }: {
      id: string;
      clientRequestId: string;
    }) => {
      const { data, error } = await client.POST(
        "/api/normalization-ai/runs/{id}/retry",
        { params: { path: { id } }, body: { clientRequestId } },
      );
      if (error) throw error;
      return data!;
    },
    onSuccess: async (run) => {
      onRunCreated?.(run);
      await invalidate();
    },
  });
  return { cancel, retry };
}
