import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import { client } from "@/lib/api-client";
import { parseProblemDetails } from "@/lib/problem-details";
import { toast } from "sonner";
import { repairDomainChange } from "@/lib/query-invalidation";
import { getSessionVersion } from "@/lib/auth";

export const requeuePreviewQueryKey = [
  "normalized-descriptions",
  "requeue-pending",
  "preview",
] as const;

export function useRequeuePendingPreview() {
  return useQuery({
    queryKey: requeuePreviewQueryKey,
    queryFn: async () => {
      const { data, error } = await client.GET(
        "/api/normalized-descriptions/requeue-pending/preview",
      );
      // Admin-gated: a bodiless 403 is normalised to `{ status: 403 }` by the
      // client middleware, so it throws instead of reading as "nothing to requeue".
      if (error) throw error;
      return data;
    },
  });
}

export function useRequeuePendingMutation() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    mutationFn: async ({
      expectedFingerprint,
    }: {
      expectedFingerprint: string;
    }) => {
      const { data, error } = await client.POST(
        "/api/normalized-descriptions/requeue-pending",
        { body: { expectedFingerprint } },
      );
      if (error) throw error;
      return data;
    },
    onSuccess: (data) => {
      const deleted = data?.deletedDescriptionCount ?? 0;
      const unlinked = data?.unlinkedItemCount ?? 0;
      if (deleted === 0) {
        toast.success("Nothing to requeue — no pending descriptions");
      } else {
        toast.success(
          `Requeued ${deleted} pending ${
            deleted === 1 ? "description" : "descriptions"
          } — ${unlinked} ${unlinked === 1 ? "item" : "items"} awaiting re-resolution`,
        );
      }
    },
    onError: (error: unknown) => {
      // No toast here — the global MutationCache handler already surfaces the server's
      // message, and a second one would double up (RECEIPTS-782). What this hook adds is
      // the refetch: a 409 means the pending set moved, so the rows on screen are stale
      // and "try again" is the wrong instinct. Pull the real ones before the operator
      // confirms anything.
      if (parseProblemDetails(error)?.status === 409) {
        queryClient.invalidateQueries({ queryKey: requeuePreviewQueryKey });
      }
    },
    onSettled: () => {
      const sessionVersion = getSessionVersion();
      return repairDomainChange(
        queryClient,
        "normalized-description",
        () => getSessionVersion() === sessionVersion,
      );
    },
  });
}
