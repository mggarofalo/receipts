import { useQuery } from "@tanstack/react-query";
import { localErrorPolicy } from "@/lib/request-error-policy";
import { client } from "@/lib/api-client";
import { queryKeys } from "@/lib/query-invalidation";

export function useTripByReceiptId(receiptId: string | null) {
  return useQuery({
    ...localErrorPolicy.query,
    queryKey: queryKeys.tripsForReceipt(receiptId),
    enabled: !!receiptId,
    queryFn: async ({ signal }) => {
      const { data, error } = await client.GET(
        "/api/trips",
        { ...localErrorPolicy.request, signal, params: { query: { receiptId: receiptId! } } },
      );
      if (error) throw error;
      return data;
    },
  });
}
