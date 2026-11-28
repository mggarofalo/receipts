import { useQueryClient } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import type { components } from "@/generated/api";
import { localErrorPolicy } from "@/lib/request-error-policy";
import { repairDomainChange, queryKeys } from "@/lib/query-invalidation";
import { getSessionVersion } from "@/lib/auth";
import { useSessionMutation } from "@/hooks/useSessionMutation";

type Revision = components["schemas"]["TaxonomyRevisionResponse"];
export type TaxonomyChangeRequest =
  components["schemas"]["TaxonomyChangeRequest"];

/**
 * The one writer of `/api/taxonomy/changes`. Callers own their inline error
 * display, so the request and mutation use the local presentation policy. The
 * thrown error is the normalised problem document, carrying `status`/`detail`.
 */
export function useTaxonomyChange(options?: {
  onSuccess?: (saved: Revision, body: TaxonomyChangeRequest) => void;
  onError?: (error: Error) => void;
}) {
  const cache = useQueryClient();
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    mutationFn: async (body: TaxonomyChangeRequest) => {
      const { data, error } = await client.POST("/api/taxonomy/changes", {
        ...localErrorPolicy.request,
        body,
      });
      if (error) throw error;
      if (!data) throw new Error("No taxonomy revision returned");
      return data;
    },
    onSuccess: async (saved, body) => {
      const sessionVersion = getSessionVersion();
      // A background read may predate this change, including one started while
      // the change was saving. Cancel it before publishing the saved revision.
      await cache.cancelQueries({
        queryKey: queryKeys.taxonomyCurrent,
        exact: true,
      });
      cache.setQueryData(queryKeys.taxonomyCurrent, saved);
      // Cancel stale projection reads (including inactive ones) before
      // refreshing them, and finish before callers close their editors.
      await repairDomainChange(
        cache,
        "taxonomy",
        () => getSessionVersion() === sessionVersion,
      );
      options?.onSuccess?.(saved, body);
    },
    onError: (error) => {
      // A 409 means the tree moved on; other rejections leave it unchanged.
      if ((error as { status?: unknown }).status === 409) {
        const sessionVersion = getSessionVersion();
        void repairDomainChange(
          cache,
          "taxonomy",
          () => getSessionVersion() === sessionVersion,
        );
      }
      options?.onError?.(error);
    },
  });
}
