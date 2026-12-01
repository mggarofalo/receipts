import { useQuery, useQueryClient } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import type { components } from "@/generated/api";
import { localErrorPolicy } from "@/lib/request-error-policy";
import { queryKeys } from "@/lib/query-invalidation";
import { useSessionMutation } from "@/hooks/useSessionMutation";

export type MappingSource = components["schemas"]["NormalizationSourceKey"];
export type MappingChange =
  components["schemas"]["CategoryMappingChangeRequest"];

/**
 * Reads one exact source's mapping and writes changes to it. Completion
 * callbacks are hook-level options rather than per-call `mutate` callbacks:
 * TanStack keeps mutation options when an observer is reset, but drops the
 * per-call ones, which would strand a form waiting on its request.
 */
export function useCategoryMapping(
  source: MappingSource,
  options?: {
    onSuccess?: () => void;
    onError?: (error: Error) => void;
  },
) {
  const cache = useQueryClient();
  const queryKey = queryKeys.categoryMapping(source);
  const inspection = useQuery({
    ...localErrorPolicy.query,
    queryKey,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.POST(
        "/api/category-mappings/inspect",
        {
          ...localErrorPolicy.request,
          signal,
          body: { source },
        },
      );
      if (error) throw error;
      if (!data) throw new Error("No mapping inspection returned");
      return data;
    },
  });
  const revisionId = inspection.data?.mapping?.taxonomyRevisionId;
  const approvedTaxonomy = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.taxonomyRevision(revisionId),
    enabled: !!revisionId,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/taxonomy/revisions/{id}", {
        ...localErrorPolicy.request,
        signal,
        params: { path: { id: revisionId! } },
      });
      if (error) throw error;
      if (!data) throw new Error("No approval taxonomy returned");
      return data;
    },
  });
  const change = useSessionMutation({
    ...localErrorPolicy.mutation,
    mutationFn: async (body: MappingChange) => {
      const { data, error } = await client.POST(
        "/api/category-mappings/changes",
        {
          ...localErrorPolicy.request,
          body,
        },
      );
      if (error) throw error;
      if (!data) throw new Error("No mapping change returned");
      return data;
    },
    onSuccess: async () => {
      await cache.invalidateQueries({ queryKey });
      options?.onSuccess?.();
    },
    onError: (error) => options?.onError?.(error),
  });
  return { inspection, approvedTaxonomy, change };
}
