import { useQuery } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import { localErrorPolicy } from "@/lib/request-error-policy";
import { queryKeys } from "@/lib/query-invalidation";

export function useYnabStatus() {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabStatus,
    refetchInterval: 30_000, // live-ish health snapshot; cheap (no live YNAB call server-side)
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/ynab/status", {
        ...localErrorPolicy.request,
        signal,
      });
      if (error) throw error;
      return data;
    },
  });
}
