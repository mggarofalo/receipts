import { localErrorPolicy, toastErrorPolicy } from "@/lib/request-error-policy";
import { invalidateDomainChange, queryKeys } from "@/lib/query-invalidation";
import { useMemo } from "react";
import { useStableQuery } from "@/hooks/useStableQuery";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import { client } from "@/lib/api-client";
import { toast } from "sonner";

export function useItemTemplates(
  offset = 0,
  limit = 50,
  sortBy?: string | null,
  sortDirection?: string | null,
  options: { enabled?: boolean; q?: string } = {},
) {
  const { enabled = true, q } = options;
  // Trimmed to undefined so a whitespace-only box is the unfiltered list and does not mint a
  // separate cache entry from the empty one (RECEIPTS-930).
  const search = q?.trim() || undefined;
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: [
      ...queryKeys.itemTemplates,
      "list",
      offset,
      limit,
      sortBy,
      sortDirection,
      search,
    ],
    enabled,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/item-templates", {
        ...localErrorPolicy.request,
        signal,
        params: {
          query: {
            offset,
            limit,
            sortBy: sortBy ?? undefined,
            sortDirection: (sortDirection ?? undefined) as
              | "asc"
              | "desc"
              | undefined,
            q: search,
          },
        },
      });
      if (error) throw error;
      return data;
    },
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({
      ...base,
      data: query.data?.data,
      total: Number(query.data?.total ?? 0),
    }),
    [base, query.data],
  );
}

export function useDeletedItemTemplates(
  offset = 0,
  limit = 50,
  sortBy?: string | null,
  sortDirection?: string | null,
) {
  const query = useQuery({
    queryKey: [
      ...queryKeys.itemTemplates,
      "deleted",
      offset,
      limit,
      sortBy,
      sortDirection,
    ],
    queryFn: async () => {
      const { data, error } = await client.GET("/api/item-templates/deleted", {
        params: {
          query: {
            offset,
            limit,
            sortBy: sortBy ?? undefined,
            sortDirection: (sortDirection ?? undefined) as
              | "asc"
              | "desc"
              | undefined,
          },
        },
      });
      if (error) throw error;
      return data;
    },
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({
      ...base,
      data: query.data?.data,
      total: Number(query.data?.total ?? 0),
    }),
    [base, query.data],
  );
}

export function useRestoreItemTemplate() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async (id: string) => {
      const { error } = await client.POST("/api/item-templates/{id}/restore", {
        ...toastErrorPolicy.request,
        params: { path: { id } },
      });
      if (error) throw error;
    },
    onSuccess: () => {
      invalidateDomainChange(queryClient, "item-template");
      toast.success("Item template restored");
    },
  });
}
