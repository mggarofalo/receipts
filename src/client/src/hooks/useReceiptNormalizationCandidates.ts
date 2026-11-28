import { useQuery } from "@tanstack/react-query";
import { client } from "@/lib/api-client";
import { localErrorPolicy } from "@/lib/request-error-policy";
import type { components } from "@/generated/api";
import {
  normalizationSourceKey,
  type ReceiptNormalizationSource,
} from "@/lib/receipt-normalization";
import { queryKeys } from "@/lib/query-invalidation";

export type ReceiptNormalizationSuggestion =
  components["schemas"]["ReceiptNormalizationSuggestionResponse"];

export function useReceiptNormalizationCandidates(
  source: ReceiptNormalizationSource,
  options?: { enabled?: boolean },
) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.normalizationEntryCandidates(
      normalizationSourceKey(source),
    ),
    enabled:
      (options?.enabled ?? true) &&
      !!source.location.trim() &&
      !!source.description.trim(),
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/receipt-items/normalization-candidates",
        {
          ...localErrorPolicy.request,
          signal,
          params: {
            query: { ...source, itemCode: source.itemCode ?? undefined },
          },
        },
      );
      if (error) throw error;
      return data!;
    },
  });
}
