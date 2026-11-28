import { useQuery } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import { localErrorPolicy } from "@/lib/request-error-policy";
import { queryKeys } from "@/lib/query-invalidation";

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
