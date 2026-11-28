import { useCallback } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import { localErrorPolicy } from "@/lib/request-error-policy";
import { queryKeys } from "@/lib/query-invalidation";

/** The current revision. Callers present failures themselves (local policy). */
export async function fetchCurrentTaxonomy(signal?: AbortSignal) {
  const { data, error } = await client.GET("/api/taxonomy", {
    ...localErrorPolicy.request,
    signal,
  });
  if (error) throw error;
  if (!data) throw new Error("No taxonomy returned");
  return data;
}

/** Complete revision, independent of classification assistance availability. */
export function useCategoryTaxonomy(enabled = true) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.taxonomyCurrent,
    enabled,
    queryFn: ({ signal }) => fetchCurrentTaxonomy(signal),
  });
}

/** A recorded revision when `revisionId` is set, otherwise the current one. */
export function useTaxonomyRevision(revisionId: string | null) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: revisionId
      ? queryKeys.taxonomyRevision(revisionId)
      : queryKeys.taxonomyCurrent,
    queryFn: async ({ signal }) => {
      if (!revisionId) return fetchCurrentTaxonomy(signal);
      const result = await client.GET("/api/taxonomy/revisions/{id}", {
        ...localErrorPolicy.request,
        params: { path: { id: revisionId } },
        signal,
      });
      if (result.error) throw result.error;
      if (!result.data) throw new Error("No taxonomy returned");
      return result.data;
    },
  });
}

/** Reads the current revision now, bypassing freshness, into the shared cache. */
export function useRefetchCurrentTaxonomy() {
  const cache = useQueryClient();
  return useCallback(
    () =>
      cache.fetchQuery({
        queryKey: queryKeys.taxonomyCurrent,
        staleTime: 0,
        queryFn: ({ signal }) => fetchCurrentTaxonomy(signal),
      }),
    [cache],
  );
}
