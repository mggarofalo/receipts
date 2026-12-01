import { toastErrorPolicy } from "@/lib/request-error-policy";
import { repairDomainChange } from "@/lib/query-invalidation";
import { useQueryClient } from "@tanstack/react-query";
import { useSessionMutation } from "@/hooks/useSessionMutation";
import { client } from "@/lib/api-client";
import { toast } from "sonner";
import type { components } from "@/generated/api";
import { getSessionVersion } from "@/lib/auth";

type NormalizedDescriptionStatus =
  components["schemas"]["NormalizedDescriptionStatus"];

function repairNormalizedDescriptionChange(
  queryClient: ReturnType<typeof useQueryClient>,
) {
  const sessionVersion = getSessionVersion();
  return repairDomainChange(
    queryClient,
    "normalized-description",
    () => getSessionVersion() === sessionVersion,
  );
}

/**
 * Each message names what actually changed, not which column was written.
 *
 * Rejection is not a status flip like the other two — it unlinks every receipt item and leaves
 * the row as a tombstone (RECEIPTS-876). "Status updated" would let an admin believe they had
 * merely re-filed the row.
 *
 * Approve is the one action with no confirmation dialog, so this toast is the only place its
 * effect is ever stated (RECEIPTS-874). "Approved as active" restated the status it had just
 * been given; what an admin needs to know is that approving moves no data and that the spending
 * report stops flagging the entry.
 */
function statusToastMessage(status: NormalizedDescriptionStatus): string {
  switch (status) {
    case "active":
      return "Approved — nothing was moved, and its spending is no longer reported as unreviewed";
    case "rejected":
      return "Rejected — items unlinked and this text will not be suggested again";
    default:
      return "Back in the review queue — its items stay linked, but its spending is reported as unreviewed";
  }
}

export function useMergeMutation() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    mutationFn: async ({
      id,
      discardId,
    }: {
      id: string;
      discardId: string;
    }) => {
      const { data, error } = await client.POST(
        "/api/normalized-descriptions/{id}/merge",
        {
          params: { path: { id } },
          body: { discardId },
        },
      );
      // The endpoint is admin-gated: a 403 arrives with no body, which the
      // client's error-normalisation middleware turns into `{ status: 403 }`,
      // so `error` is truthy for every failure. A 404 (an id no longer exists)
      // reaches the global handler as the server's problem document.
      if (error) throw error;
      return data;
    },
    onSuccess: (data) => {
      const count = data?.itemsRelinkedCount ?? 0;
      if (count > 0) {
        toast.success(
          `Merged — ${count} item${count === 1 ? "" : "s"} re-linked`,
        );
      } else {
        // Zero now means one thing: the merge happened and the discarded row had
        // no live items to move. It used to also mean "one of those ids does not
        // exist", which the server answers with a 404 since RECEIPTS-891 — so
        // this message can finally claim the merge took place.
        toast.success("Merged — no items needed re-linking");
      }
    },
    onSettled: () => repairNormalizedDescriptionChange(queryClient),
  });
}

export function useSplitMutation() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    mutationFn: async ({
      id,
      receiptItemIds,
      canonicalName,
    }: {
      id: string;
      receiptItemIds: string[];
      canonicalName: string;
    }) => {
      const { data, error } = await client.POST(
        "/api/normalized-descriptions/{id}/split",
        {
          params: { path: { id } },
          body: { receiptItemIds, canonicalName },
        },
      );
      if (error) throw error;
      return data;
    },
    onSuccess: (_data, variables) => {
      const count = variables.receiptItemIds.length;
      toast.success(
        `${count} ${count === 1 ? "item" : "items"} split into "${variables.canonicalName}"`,
      );
    },
    onSettled: () => repairNormalizedDescriptionChange(queryClient),
  });
}

export function useRenameMutation() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    mutationFn: async ({
      id,
      displayLabel,
    }: {
      id: string;
      displayLabel: string | null;
    }) => {
      const { data, error } = await client.PATCH(
        "/api/normalized-descriptions/{id}/rename",
        {
          params: { path: { id } },
          body: { displayLabel },
        },
      );
      if (error) throw error;
      return data;
    },
    onSuccess: (_data, variables) => {
      toast.success(
        variables.displayLabel === null
          ? "Name cleared — showing the matched text again"
          : `Renamed to "${variables.displayLabel}"`,
      );
    },
    onSettled: () => repairNormalizedDescriptionChange(queryClient),
  });
}

/**
 * Records that a row is an existing item template's item (RECEIPTS-930).
 *
 * The row the caller pointed at usually does not survive: unless it already was the template's
 * canonical entry, it is consolidated into that entry and deleted. `merged` says which happened,
 * and the toast has to distinguish them — "linked" reads as harmless, and one of the two cases
 * deleted a row and moved its receipt items.
 */
export function useLinkTemplateMutation() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    ...toastErrorPolicy.mutation,
    mutationFn: async ({
      id,
      itemTemplateId,
    }: {
      id: string;
      itemTemplateId: string;
    }) => {
      const { data, error } = await client.POST(
        "/api/normalized-descriptions/{id}/link-template",
        {
          ...toastErrorPolicy.request,
          params: { path: { id } },
          body: { itemTemplateId },
        },
      );
      if (error) throw error;
      return data;
    },
    onSuccess: (data) => {
      const name = data?.description?.displayName ?? "the template's entry";
      if (!data?.merged) {
        toast.success(`Linked to the template — nothing was moved or deleted`);
        return;
      }

      const count = data.itemsRelinkedCount ?? 0;
      toast.success(
        count > 0
          ? `Consolidated into "${name}" — ${count} item${count === 1 ? "" : "s"} re-linked`
          : // "No live items", not "no items": the count is live-only, while the merge also
            // re-points trashed ones. Claiming nothing moved would be false for a row whose items
            // are all in the recycle bin.
            `Consolidated into "${name}" — no live items needed re-linking`,
      );
    },
    onSettled: () => repairNormalizedDescriptionChange(queryClient),
  });
}

export function useUpdateStatusMutation() {
  const queryClient = useQueryClient();
  return useSessionMutation({
    mutationFn: async ({
      id,
      expectedStatus,
      status,
    }: {
      id: string;
      /** The status the admin was looking at. The server answers 409 if the row has moved on since. */
      expectedStatus: NormalizedDescriptionStatus;
      status: NormalizedDescriptionStatus;
    }) => {
      const { error } = await client.PATCH(
        "/api/normalized-descriptions/{id}/status",
        {
          params: { path: { id } },
          body: { expectedStatus, status },
        },
      );
      // Success is a bodiless 204; a bodiless failure is still a truthy
      // `{ status }` error thanks to the client's normalisation middleware.
      if (error) throw error;
    },
    onSuccess: (_data, variables) => {
      toast.success(statusToastMessage(variables.status));
    },
    onSettled: () => repairNormalizedDescriptionChange(queryClient),
  });
}
