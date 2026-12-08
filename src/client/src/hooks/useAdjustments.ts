import { toastErrorPolicy } from "@/lib/request-error-policy";
import { invalidateDomainChange, queryKeys } from "@/lib/query-invalidation";
import { useMemo } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useStableQuery } from "@/hooks/useStableQuery";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import { client } from "@/lib/api-client";
import { fetchAllTrashed } from "@/lib/fetch-all-trashed";
import { toast } from "sonner";

export function useCreateAdjustment() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async ({
      receiptId,
      body,
    }: {
      receiptId: string;
      body: {
        type: string;
        amount: number;
        description?: string | null;
      };
    }) => {
      const { data, error } = await client.POST(
        "/api/receipts/{receiptId}/adjustments",
        { ...toastErrorPolicy.request, params: { path: { receiptId } }, body },
      );
      if (error) throw error;
      return data;
    },
    onSuccess: () => {
      invalidateDomainChange(queryClient, "adjustment");
      toast.success("Adjustment created");
    },
  });
}

export function useUpdateAdjustment() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async ({
      body,
    }: {
      body: {
        id: string;
        type: string;
        amount: number;
        description?: string | null;
      };
    }) => {
      const { error } = await client.PUT("/api/adjustments/{id}", {
        ...toastErrorPolicy.request,
        params: { path: { id: body.id } },
        body,
      });
      if (error) throw error;
    },
    onSuccess: () => {
      invalidateDomainChange(queryClient, "adjustment");
      toast.success("Adjustment updated");
    },
  });
}

export function useDeleteAdjustments() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async (ids: string[]) => {
      const { error } = await client.DELETE("/api/adjustments", {
        ...toastErrorPolicy.request,
        body: ids,
      });
      if (error) throw error;
    },
    onMutate: async (ids) => {
      await queryClient.cancelQueries({ queryKey: queryKeys.adjustments });
      const previous = queryClient.getQueriesData<{
        data: { id: string }[];
        total: number;
      }>({ queryKey: queryKeys.adjustmentLists });
      for (const [key] of previous) {
        queryClient.setQueryData(
          key,
          (
            old:
              | {
                  data: { id: string }[];
                  total: number;
                  offset: number;
                  limit: number;
                }
              | undefined,
          ) => {
            if (!old?.data) return old;
            const filtered = old.data.filter((item) => !ids.includes(item.id));
            return {
              ...old,
              data: filtered,
              total: old.total - (old.data.length - filtered.length),
            };
          },
        );
      }
      return { previous };
    },
    onError: (_err, _ids, context) => {
      for (const [key, data] of context?.previous ?? []) {
        queryClient.setQueryData(key, data);
      }
    },
    onSettled: () => {
      invalidateDomainChange(queryClient, "adjustment");
    },
    onSuccess: () => {
      toast.success("Adjustment(s) deleted");
    },
  });
}

export function useDeletedAdjustments() {
  const query = useQuery({
    queryKey: queryKeys.deletedAdjustments,
    queryFn: ({ signal }) =>
      fetchAllTrashed(async ({ offset, limit, signal }) => {
        const { data, error } = await client.GET("/api/adjustments/deleted", {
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

export function useRestoreAdjustment() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async (id: string) => {
      const { error } = await client.POST("/api/adjustments/{id}/restore", {
        ...toastErrorPolicy.request,
        params: { path: { id } },
      });
      if (error) throw error;
    },
    onSuccess: () => {
      invalidateDomainChange(queryClient, "adjustment");
      toast.success("Adjustment restored");
    },
  });
}
