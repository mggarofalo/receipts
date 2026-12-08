import { useCallback, useMemo, useState } from "react";
import { useStableQuery } from "@/hooks/useStableQuery";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import { localErrorPolicy, toastErrorPolicy } from "@/lib/request-error-policy";
import { assertSessionCurrent, getSessionVersion } from "@/lib/auth";
import { client } from "@/lib/api-client";
import { requestTimeout } from "@/lib/request-timeout";
import { fetchAllOffsetPages } from "@/lib/fetch-all-offset-pages";
import {
  BULK_YNAB_CHUNK_SIZE,
  sendInChunks,
  type ChunkProgress,
} from "@/lib/send-in-chunks";
import type { components } from "@/generated/api";
import { toast } from "sonner";
import { isUnsettledYnabSyncStatus } from "@/lib/ynab-push-status";
import {
  queryKeys,
  repairDomainChanges,
  type DomainChange,
} from "@/lib/query-invalidation";

const budgetDependentYnabQueryKeys = [
  queryKeys.ynabAccounts,
  queryKeys.ynabAccountMappings,
  queryKeys.ynabCategories,
  queryKeys.ynabEnvelopeMappings,
  queryKeys.ynabStaleMappings,
  queryKeys.ynabSplitComparison,
  queryKeys.ynabReceiptSyncStatuses,
  queryKeys.ynabSyncStatus,
] as const;

const ynabBudgetChanges = [
  "ynab-budget",
] as const satisfies readonly DomainChange[];
const ynabMappingChanges = [
  "ynab-mapping",
] as const satisfies readonly DomainChange[];
// A bulk chunk works through up to 100 receipts one at a time on the server, each with
// YNAB calls, which can outlast the default request timeout.
const bulkYnabRequest = {
  ...localErrorPolicy.request,
  middleware: [...localErrorPolicy.request.middleware, requestTimeout(300_000)],
};

const ynabSyncChanges = [
  "ynab-sync-record",
  "ynab-sync-event",
] as const satisfies readonly DomainChange[];
const ynabSyncEventChanges = [
  "ynab-sync-event",
] as const satisfies readonly DomainChange[];

function useYnabSettlementRepair(changes: readonly DomainChange[]) {
  const queryClient = useQueryClient();
  const [sessionVersion] = useState(getSessionVersion);
  return useCallback(
    () =>
      repairDomainChanges(
        queryClient,
        changes,
        () => getSessionVersion() === sessionVersion,
      ),
    [changes, queryClient, sessionVersion],
  );
}

export function useYnabConnectionStatus() {
  const repairAfterValidation = useYnabSettlementRepair(ynabSyncEventChanges);
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabConnectionStatus,
    staleTime: 5 * 60 * 1000, // 5 min — matches backend budget cache TTL
    queryFn: async ({ signal }) => {
      try {
        const { data, error } = await client.GET(
          "/api/ynab/connection-status",
          { ...localErrorPolicy.request, signal },
        );
        if (error) throw error;
        return data;
      } finally {
        // This read appends a validation event before its final status lookup.
        // Repair its projections even when SignalR is unavailable or that later
        // lookup makes the request fail after the event commit.
        await repairAfterValidation();
      }
    },
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({
      ...base,
      isConfigured: query.data?.isConfigured ?? false,
      isConnected: query.data?.isConnected ?? false,
      lastSuccessfulSyncUtc: query.data?.lastSuccessfulSyncUtc ?? null,
    }),
    [base, query.data],
  );
}

export function useYnabBudgets() {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabBudgets,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/ynab/budgets", {
        ...localErrorPolicy.request,
        signal,
      });
      if (error) throw error;
      return data;
    },
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({ ...base, budgets: query.data?.data ?? [] }),
    [base, query.data],
  );
}

export function useSelectedYnabBudget() {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabSelectedBudget,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/ynab/settings/budget", {
        ...localErrorPolicy.request,
        signal,
      });
      if (error) throw error;
      return data;
    },
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({
      ...base,
      selectedBudgetId: query.data?.selectedBudgetId ?? null,
    }),
    [base, query.data],
  );
}

export function useSelectYnabBudget() {
  const queryClient = useQueryClient();
  const [sessionVersion] = useState(getSessionVersion);
  const repairOnSettled = useYnabSettlementRepair(ynabBudgetChanges);
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    onMutate: async () => {
      await Promise.all(
        budgetDependentYnabQueryKeys.map((queryKey) =>
          queryClient.cancelQueries({ queryKey }),
        ),
      );
    },
    mutationFn: async (budgetId: string) => {
      const { error } = await client.PUT("/api/ynab/settings/budget", {
        ...toastErrorPolicy.request,
        body: { budgetId },
      });
      if (error) throw error;
    },
    onSuccess: (_, budgetId) => {
      queryClient.setQueryData(queryKeys.ynabSelectedBudget, {
        selectedBudgetId: budgetId,
      });
      assertSessionCurrent(sessionVersion);
      toast.success("YNAB budget selected");
    },
    onSettled: repairOnSettled,
  });
}

export function useYnabAccounts(enabled = true, budgetId?: string | null) {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabAccountsFor(budgetId),
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/ynab/accounts", {
        ...localErrorPolicy.request,
        signal,
      });
      if (error) throw error;
      return data;
    },
    enabled,
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({ ...base, accounts: query.data?.data ?? [] }),
    [base, query.data],
  );
}

export function useYnabAccountMappings(
  enabled = true,
  budgetId?: string | null,
) {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabAccountMappingsFor(budgetId),
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/ynab/account-mappings", {
        ...localErrorPolicy.request,
        signal,
      });
      if (error) throw error;
      return data;
    },
    enabled,
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({ ...base, mappings: query.data?.data ?? [] }),
    [base, query.data],
  );
}

export function useCreateYnabAccountMapping() {
  const repairOnSettled = useYnabSettlementRepair(ynabMappingChanges);
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async (body: {
      receiptsAccountId: string;
      ynabAccountId: string;
      ynabAccountName: string;
      ynabBudgetId: string;
    }) => {
      const { data, error } = await client.POST("/api/ynab/account-mappings", {
        ...toastErrorPolicy.request,
        body,
      });
      if (error) throw error;
      return data;
    },
    onSuccess: () => {
      toast.success("Account mapping created");
    },
    onSettled: repairOnSettled,
  });
}

export function useUpdateYnabAccountMapping() {
  const repairOnSettled = useYnabSettlementRepair(ynabMappingChanges);
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async (params: {
      id: string;
      ynabAccountId: string;
      ynabAccountName: string;
      ynabBudgetId: string;
    }) => {
      const { error } = await client.PUT("/api/ynab/account-mappings/{id}", {
        ...toastErrorPolicy.request,
        params: { path: { id: params.id } },
        body: {
          ynabAccountId: params.ynabAccountId,
          ynabAccountName: params.ynabAccountName,
          ynabBudgetId: params.ynabBudgetId,
        },
      });
      if (error) throw error;
    },
    onSuccess: () => {
      toast.success("Account mapping updated");
    },
    onSettled: repairOnSettled,
  });
}

export function useDeleteYnabAccountMapping() {
  const repairOnSettled = useYnabSettlementRepair(ynabMappingChanges);
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async (id: string) => {
      const { error } = await client.DELETE("/api/ynab/account-mappings/{id}", {
        ...toastErrorPolicy.request,
        params: { path: { id } },
      });
      if (error) throw error;
    },
    onSuccess: () => {
      toast.success("Account mapping removed");
    },
    onSettled: repairOnSettled,
  });
}

export function useYnabCategories(enabled = true, budgetId?: string | null) {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabCategoriesFor(budgetId),
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/ynab/categories", {
        ...localErrorPolicy.request,
        signal,
      });
      if (error) throw error;
      return data;
    },
    enabled,
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({ ...base, categories: query.data?.data ?? [] }),
    [base, query.data],
  );
}

export function useYnabEnvelopeMappings(
  enabled = true,
  budgetId?: string | null,
) {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabEnvelopeMappingsFor(budgetId),
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/ynab/envelope-mappings", {
        ...localErrorPolicy.request,
        signal,
      });
      if (error) throw error;
      return data;
    },
    enabled,
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({ ...base, mappings: query.data?.data ?? [] }),
    [base, query.data],
  );
}

export function useSetYnabEnvelopeMapping() {
  const repairOnSettled = useYnabSettlementRepair(ynabMappingChanges);
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async ({
      envelopeId,
      ...body
    }: {
      envelopeId: string;
      ynabCategoryId: string;
      ynabCategoryName: string;
      ynabCategoryGroupName: string;
      ynabBudgetId: string;
    }) => {
      const { data, error } = await client.PUT(
        "/api/ynab/envelope-mappings/{envelopeId}",
        {
          ...toastErrorPolicy.request,
          params: { path: { envelopeId } },
          body,
        },
      );
      if (error) throw error;
      return data;
    },
    onSuccess: () => {
      toast.success("Envelope linked to YNAB");
    },
    onSettled: repairOnSettled,
  });
}

export function useDeleteYnabEnvelopeMapping() {
  const repairOnSettled = useYnabSettlementRepair(ynabMappingChanges);
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async (envelopeId: string) => {
      const { error } = await client.DELETE(
        "/api/ynab/envelope-mappings/{envelopeId}",
        { ...toastErrorPolicy.request, params: { path: { envelopeId } } },
      );
      if (error) throw error;
    },
    onSuccess: () => {
      toast.success("Envelope unlinked from YNAB");
    },
    onSettled: repairOnSettled,
  });
}

export function useStaleMappings(enabled = true, budgetId?: string | null) {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabStaleMappingsFor(budgetId),
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/ynab/stale-mappings", {
        ...localErrorPolicy.request,
        signal,
      });
      if (error) throw error;
      return data;
    },
    enabled,
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({
      ...base,
      staleAccountMappingCount: query.data?.staleAccountMappingCount ?? 0,
      staleCategoryMappingCount: query.data?.staleCategoryMappingCount ?? 0,
      hasStaleMappings:
        (query.data?.staleAccountMappingCount ?? 0) > 0 ||
        (query.data?.staleCategoryMappingCount ?? 0) > 0,
    }),
    [base, query.data],
  );
}

export function useClearStaleMappings() {
  const repairOnSettled = useYnabSettlementRepair(ynabMappingChanges);
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async () => {
      const { data, error } = await client.DELETE(
        "/api/ynab/stale-mappings",
        toastErrorPolicy.request,
      );
      if (error) throw error;
      return data;
    },
    onSuccess: (data) => {
      const total =
        (data?.deletedAccountMappings ?? 0) +
        (data?.deletedCategoryMappings ?? 0);
      toast.success(`Cleared ${total} stale mapping(s)`);
    },
    onSettled: repairOnSettled,
  });
}

export type YnabMemoSyncOutcome = components["schemas"]["YnabMemoSyncOutcome"];
export type YnabTransactionCandidateDto =
  components["schemas"]["YnabTransactionCandidate"];
export type YnabMemoSyncResult =
  components["schemas"]["YnabMemoSyncResultItem"];

export function isCompletedYnabMemoResolution(
  result: YnabMemoSyncResult | null | undefined,
): boolean {
  return result?.outcome === "synced" || result?.outcome === "alreadySynced";
}

function showMemoSyncResultsToast(results: YnabMemoSyncResult[]): void {
  const syncedCount = results.filter(
    (result) => result.outcome === "synced",
  ).length;
  const failedCount = results.filter(
    (result) => result.outcome === "failed",
  ).length;

  if (syncedCount > 0 && failedCount > 0) {
    toast.warning(
      `Synced ${syncedCount} transaction memo(s) to YNAB; ${failedCount} failed`,
    );
  } else if (failedCount > 0) {
    toast.error(`Failed to sync ${failedCount} transaction memo(s) to YNAB`);
  } else if (syncedCount > 0) {
    toast.success(`Synced ${syncedCount} transaction memo(s) to YNAB`);
  } else {
    toast.info("No transactions were synced");
  }
}
export function useSyncYnabMemos() {
  const repairOnSettled = useYnabSettlementRepair(ynabSyncChanges);
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    mutationFn: async (receiptId: string) => {
      const { data, error } = await client.POST("/api/ynab/sync-memos", {
        ...localErrorPolicy.request,
        body: { receiptId },
      });
      if (error) throw error;
      return data;
    },
    onSuccess: (data) => {
      showMemoSyncResultsToast(data?.results ?? []);
    },
    onSettled: repairOnSettled,
  });
}

/**
 * Progress of a bulk YNAB action sent in more than one request; null while it
 * fits in one request or nothing is running.
 */
function useChunkProgress() {
  const [progress, setProgress] = useState<ChunkProgress | null>(null);
  const run = useCallback(
    async <T>(
      ids: string[],
      send: (chunk: string[]) => Promise<T[]>,
    ): Promise<T[]> => {
      const chunked = ids.length > BULK_YNAB_CHUNK_SIZE;
      if (chunked) setProgress({ done: 0, total: ids.length });
      try {
        return await sendInChunks(ids, send, chunked ? setProgress : undefined);
      } finally {
        if (chunked) setProgress(null);
      }
    },
    [],
  );
  return { progress, run };
}

export function useSyncYnabMemosBulk() {
  const repairOnSettled = useYnabSettlementRepair(ynabSyncChanges);
  const { progress, run } = useChunkProgress();
  const mutation = useSessionMutation({
    ...localErrorPolicy.mutation,
    // The endpoint accepts at most 100 receipt IDs (RECEIPTS-1364).
    mutationFn: async (receiptIds: string[]) => ({
      results: await run(receiptIds, async (chunk) => {
        const { data, error } = await client.POST("/api/ynab/sync-memos/bulk", {
          ...bulkYnabRequest,
          body: { receiptIds: chunk },
        });
        if (error) throw error;
        return data?.results ?? [];
      }),
    }),
    onSuccess: (data) => {
      showMemoSyncResultsToast(data.results);
    },
    onSettled: repairOnSettled,
  });
  return { ...mutation, progress };
}

export function useResolveYnabMemoSync() {
  const repairOnSettled = useYnabSettlementRepair(ynabSyncChanges);
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    mutationFn: async (params: {
      localTransactionId: string;
      ynabTransactionId: string;
    }) => {
      const { data, error } = await client.POST(
        "/api/ynab/sync-memos/resolve",
        { ...localErrorPolicy.request, body: params },
      );
      if (error) throw error;
      return data;
    },
    onSuccess: (data) => {
      if (data?.outcome === "synced") {
        toast.success("YNAB memo sync resolved");
      } else if (data?.outcome === "alreadySynced") {
        toast.info("YNAB memo was already synced");
      } else if (data?.outcome === "failed") {
        toast.error(data.error ?? "Failed to resolve YNAB memo sync");
      } else if (data?.outcome === "reconciledSkipped") {
        toast.warning(
          data.error ??
            "The YNAB transaction is reconciled and was not changed",
        );
      } else if (data?.outcome === "currencySkipped") {
        toast.warning(
          data.error ??
            "The transaction currency is not supported for memo sync",
        );
      } else {
        toast.warning(data?.error ?? "YNAB memo sync was not resolved");
      }
    },
    onSettled: repairOnSettled,
  });
}

export function useMemoSyncSummary(results: YnabMemoSyncResult[] | undefined) {
  return useMemo(() => {
    if (!results) return null;
    return {
      synced: results.filter((r) => r.outcome === "synced").length,
      alreadySynced: results.filter((r) => r.outcome === "alreadySynced")
        .length,
      noMatch: results.filter((r) => r.outcome === "noMatch").length,
      ambiguous: results.filter((r) => r.outcome === "ambiguous").length,
      currencySkipped: results.filter((r) => r.outcome === "currencySkipped")
        .length,
      reconciledSkipped: results.filter(
        (r) => r.outcome === "reconciledSkipped",
      ).length,
      failed: results.filter((r) => r.outcome === "failed").length,
      total: results.length,
    };
  }, [results]);
}

export type SplitLineDto = components["schemas"]["SplitLine"];
export type TransactionSplitComparisonDto =
  components["schemas"]["TransactionSplitComparison"];
export type ReceiptYnabSplitComparisonResponse =
  components["schemas"]["ReceiptYnabSplitComparisonResponse"];
export type YnabSplitCategoryView =
  ReceiptYnabSplitComparisonResponse["categoryView"];

/**
 * Fetches the YNAB split comparison for a receipt.
 *
 * `enabled` should be set to whether YNAB is configured: the endpoint is
 * guarded by `[RequireYnabConfigured]` and returns 503 when YNAB is not set
 * up, so callers must not fire this query unless a connection exists.
 */
export function useYnabSplitComparison(
  receiptId: string | undefined,
  enabled = true,
  categoryView: YnabSplitCategoryView = "asClassified",
) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabSplitComparisonFor(receiptId, categoryView),
    queryFn: async ({
      signal,
    }): Promise<ReceiptYnabSplitComparisonResponse> => {
      if (!receiptId) throw new Error("Receipt ID is required");
      const { data, error } = await client.GET(
        "/api/ynab/receipts/{receiptId}/split-comparison",
        {
          ...localErrorPolicy.request,
          signal,
          params: {
            path: { receiptId },
            ...(categoryView === "currentHierarchy"
              ? { query: { categoryView } }
              : {}),
          },
        },
      );
      if (error) throw error;
      if (!data) throw new Error("YNAB split comparison response was empty");
      return data;
    },
    enabled: !!receiptId && enabled,
    retry: false,
  });
}

type PushYnabTransactionsResponse =
  components["schemas"]["PushYnabTransactionsResponse"];

function isPushYnabResult(body: unknown): body is PushYnabTransactionsResponse {
  if (typeof body !== "object" || body === null) return false;
  const candidate = body as Record<string, unknown>;
  return (
    typeof candidate.success === "boolean" &&
    typeof candidate.operationStatus === "string" &&
    Array.isArray(candidate.pushedTransactions)
  );
}

export function usePushYnabTransactions() {
  const repairOnSettled = useYnabSettlementRepair(ynabSyncChanges);
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    mutationFn: async (receiptId: string) => {
      const { data, error, response } = await client.POST(
        "/api/ynab/push-transactions",
        { ...localErrorPolicy.request, body: { receiptId } },
      );
      // A refused push answers 400 with a push result, not a problem document: its
      // error, unmapped envelopes and per-transaction status are the outcome to show.
      const outcome =
        error && response?.status === 400 && isPushYnabResult(error)
          ? error
          : data;
      if (error && !outcome) throw error;
      if (!outcome) throw new Error("YNAB push response was empty");
      // Stamp arrival so readers can tell a later persisted status from this one.
      return { ...outcome, receivedAt: Date.now() };
    },
    onSuccess: (data) => {
      const unsettled = isUnsettledYnabSyncStatus(data.operationStatus);
      if (data.error && (data.success || unsettled)) {
        toast.warning(data.error);
      } else if (unsettled) {
        toast.warning("YNAB push status needs review before retrying");
      } else if (data.success) {
        toast.success(
          `Pushed ${data.pushedTransactions.length} transaction(s) to YNAB`,
        );
      } else {
        toast.error(data.error ?? "Failed to push transactions to YNAB");
      }
    },
    onSettled: repairOnSettled,
  });
}

export function useBulkPushYnabTransactions() {
  const repairOnSettled = useYnabSettlementRepair(ynabSyncChanges);
  const { progress, run } = useChunkProgress();
  const mutation = useSessionMutation({
    ...localErrorPolicy.mutation,
    // The endpoint accepts at most 100 receipt IDs (RECEIPTS-1364).
    mutationFn: async (receiptIds: string[]) => ({
      results: await run(receiptIds, async (chunk) => {
        const { data, error } = await client.POST(
          "/api/ynab/push-transactions/bulk",
          { ...bulkYnabRequest, body: { receiptIds: chunk } },
        );
        if (error) throw error;
        if (!data) throw new Error("YNAB bulk push response was empty");
        return data.results;
      }),
    }),
    onSuccess: (data) => {
      const results = data?.results ?? [];
      const total = results.length;
      if (total === 0) return;

      const succeeded = results.filter(
        (r) => r.result.operationStatus === "synced",
      ).length;
      const needsReview = results.filter((r) =>
        isUnsettledYnabSyncStatus(r.result.operationStatus),
      ).length;
      const failed = total - succeeded - needsReview;

      // Aggregate the distinct unmapped categories the server reported across
      // the failed receipts so the user knows exactly what to map (the same
      // detail the single-receipt push button surfaces). RECEIPTS-783.
      const unmapped = Array.from(
        new Set(results.flatMap((r) => r.result.unmappedCategories ?? [])),
      );
      const withoutEnvelope = Array.from(
        new Set(results.flatMap((r) => r.result.itemsWithoutEnvelope ?? [])),
      );
      const unmappedSuffix =
        (withoutEnvelope.length
          ? ` Items with no envelope: ${withoutEnvelope.join(", ")}. Choose an envelope on each item.`
          : "") +
        (unmapped.length
          ? ` Unmapped envelopes: ${unmapped.join(", ")}. Link their envelopes in YNAB Settings.`
          : "");

      if (needsReview > 0) {
        toast.warning(
          `Pushed ${succeeded}/${total} receipt(s); ${needsReview} need review${failed > 0 ? `; ${failed} failed` : ""}.${unmappedSuffix}`,
        );
      } else if (succeeded === 0) {
        // Every receipt failed — this is an error, not a success.
        toast.error(
          `Failed to push ${failed} receipt(s) to YNAB.${unmappedSuffix}`,
        );
      } else if (failed > 0) {
        // Partial success — warn and name what needs attention.
        toast.warning(
          `Pushed ${succeeded}/${total} receipt(s); ${failed} failed.${unmappedSuffix}`,
        );
      } else {
        toast.success(`Pushed ${succeeded}/${total} receipt(s) to YNAB`);
      }
    },
    onSettled: repairOnSettled,
  });
  return { ...mutation, progress };
}

export async function fetchAllReceiptIds(signal?: AbortSignal): Promise<{
  ids: string[];
  total: number;
}> {
  const { items, total } = await fetchAllOffsetPages(
    async ({ offset, limit, signal }) => {
      const { data, error } = await client.GET("/api/receipts", {
        ...localErrorPolicy.request,
        signal,
        params: { query: { offset, limit } },
      });
      if (error) throw error;
      return data;
    },
    {
      signal,
      totalChangedMessage: "The receipt list changed while it was being loaded",
    },
  );
  const ids = new Set<string>();
  for (const r of items) {
    if (r.id) ids.add(r.id);
  }
  return { ids: Array.from(ids), total };
}

export function useAllReceiptIds(enabled = true) {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.receiptIds,
    queryFn: ({ signal }) => fetchAllReceiptIds(signal),
    enabled,
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({
      ...base,
      receiptIds: query.data?.ids ?? [],
      totalReceipts: query.data?.total ?? 0,
      isTruncated:
        query.data !== undefined && query.data.total !== query.data.ids.length,
    }),
    [base, query.data],
  );
}

export const UNSETTLED_SYNC_STATUS_POLL_MS = 10_000;

export type ReceiptYnabSyncStatusValue =
  components["schemas"]["ReceiptYnabSyncStatusValue"];
type ReceiptYnabSyncStatusListResponse =
  components["schemas"]["ReceiptYnabSyncStatusListResponse"];

export function useReceiptYnabSyncStatuses(
  receiptIds: string[],
  enabled = true,
) {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabReceiptSyncStatusesFor(receiptIds),
    queryFn: async ({ signal }): Promise<ReceiptYnabSyncStatusListResponse> => {
      if (receiptIds.length === 0) return { data: [] };
      const res = await client.GET("/api/ynab/receipt-sync-statuses", {
        ...localErrorPolicy.request,
        signal,
        params: { query: { receiptIds } },
      });
      if ("error" in res) throw res.error;
      return res.data;
    },
    enabled: enabled && receiptIds.length > 0,
    retry: false,
    staleTime: 30_000,
    // A pending push settles server-side; keep reading until it does. An unknown
    // push waits for a person (see useYnabPushReviews), so polling cannot settle it.
    refetchInterval: (query) =>
      query.state.data?.data.some((item) => item.syncStatus === "pending")
        ? UNSETTLED_SYNC_STATUS_POLL_MS
        : false,
  });
  const base = useStableQuery(query);
  // Keep the map's identity across polls that return unchanged data.
  const statusMap = useMemo(() => {
    const map = new Map<string, ReceiptYnabSyncStatusValue>();
    for (const item of query.data?.data ?? []) {
      map.set(item.receiptId, item.syncStatus);
    }
    return map;
  }, [query.data]);
  return useMemo(
    () => ({ ...base, statusMap, statusesUpdatedAt: query.dataUpdatedAt }),
    [base, statusMap, query.dataUpdatedAt],
  );
}

export function useYnabRateLimitStatus(enabled = true) {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabRateLimitStatus,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET("/api/ynab/rate-limit-status", {
        ...localErrorPolicy.request,
        signal,
      });
      if (error) throw error;
      return data;
    },
    enabled,
    refetchInterval: 30_000,
  });
  const base = useStableQuery(query);
  return useMemo(
    () => ({
      ...base,
      rateLimitStatus: query.data ?? null,
    }),
    [base, query.data],
  );
}

export type YnabPushReview = components["schemas"]["YnabPushReview"];
type YnabPushReviewResult = components["schemas"]["YnabPushReviewResult"];

/** Payments of a receipt whose push outcome is unknown, with YNAB candidates. */
export function useYnabPushReviews(receiptId: string, enabled = true) {
  const query = useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.ynabPushReviewsFor(receiptId),
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/ynab/receipts/{receiptId}/push-reviews",
        {
          ...localErrorPolicy.request,
          signal,
          params: { path: { receiptId } },
        },
      );
      if (error) throw error;
      return data?.data ?? [];
    },
    enabled,
    retry: false,
  });
  return useStableQuery(query);
}

function useYnabPushReviewAction(
  send: (localTransactionId: string, ynabTransactionId?: string) => Promise<{
    data?: YnabPushReviewResult;
    error?: unknown;
  }>,
  successMessage: string,
) {
  const repairOnSettled = useYnabSettlementRepair(ynabSyncChanges);
  return useSessionMutation({
    ...localErrorPolicy.mutation,
    mutationFn: async ({
      localTransactionId,
      ynabTransactionId,
    }: {
      localTransactionId: string;
      ynabTransactionId?: string;
    }) => {
      const { data, error } = await send(localTransactionId, ynabTransactionId);
      if (error) throw error;
      if (!data) throw new Error("YNAB review response was empty");
      return data;
    },
    onSuccess: (data) => {
      if (data.resolved) toast.success(successMessage);
    },
    onSettled: repairOnSettled,
  });
}

/** Settle a push that needs review as already in YNAB, bound to one transaction. */
export function useMarkYnabPushInYnab() {
  return useYnabPushReviewAction(
    (localTransactionId, ynabTransactionId) =>
      client.POST("/api/ynab/push-reviews/{localTransactionId}/in-ynab", {
        ...localErrorPolicy.request,
        params: { path: { localTransactionId } },
        body: { ynabTransactionId: ynabTransactionId ?? "" },
      }),
    "Payment marked as in YNAB",
  );
}

/** Settle a push that needs review: it never reached YNAB, so the next push rebuilds it. */
export function useMarkYnabPushNotInYnab() {
  return useYnabPushReviewAction(
    (localTransactionId) =>
      client.POST("/api/ynab/push-reviews/{localTransactionId}/not-in-ynab", {
        ...localErrorPolicy.request,
        params: { path: { localTransactionId } },
      }),
    "Payment marked as not in YNAB",
  );
}
