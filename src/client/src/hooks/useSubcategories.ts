import { invalidateDomainChange, queryKeys } from "@/lib/query-invalidation";
import { useMemo } from "react";
import { useStableQuery } from "@/hooks/useStableQuery";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import { client } from "@/lib/api-client";
import { fetchAllTrashed } from "@/lib/fetch-all-trashed";
import { toast } from "sonner";

export function useDeletedSubcategories() {
  const query = useQuery({
    queryKey: queryKeys.deletedSubcategories,
    queryFn: ({ signal }) =>
      fetchAllTrashed(async ({ offset, limit, signal }) => {
        const { data, error } = await client.GET("/api/subcategories/deleted", {
          params: { query: { offset, limit } },
          signal,
        });
        if (error) throw error;
        return data;
      }, signal),
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({ ...base, data: query.data, total: query.data?.length ?? 0 }),
    [base, query.data],
  );
}

export function useRestoreSubcategory() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    mutationFn: async (id: string) => {
      const { error } = await client.POST("/api/subcategories/{id}/restore", {
        params: { path: { id } },
      });
      if (error) throw error;
    },
    onSuccess: () => {
      invalidateDomainChange(queryClient, "subcategory");
      toast.success("Subcategory restored");
    },
  });
}
