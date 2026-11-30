import {
  usePushYnabTransactions,
  type ReceiptYnabSyncStatusValue,
} from "@/hooks/useYnab";
import { Button } from "@/components/ui/button";
import { Spinner } from "@/components/ui/spinner";
import { YnabSyncBadge } from "@/components/YnabSyncBadge";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { extractErrorMessage } from "@/lib/problem-details";
import {
  isPushAttemptCurrent,
  resolveYnabPushStatus,
} from "@/lib/ynab-push-status";

interface YnabPushButtonProps {
  receiptId: string;
  hasTransactions: boolean;
  persistedSyncStatus?: ReceiptYnabSyncStatusValue;
  /** Client time the persisted status was last read (TanStack `dataUpdatedAt`). */
  persistedSyncStatusUpdatedAt?: number;
  syncStatusUnavailable?: boolean;
}

export function YnabPushButton({
  receiptId,
  hasTransactions,
  persistedSyncStatus,
  persistedSyncStatusUpdatedAt,
  syncStatusUnavailable = false,
}: YnabPushButtonProps) {
  const pushMutation = usePushYnabTransactions();

  const handlePush = () => {
    pushMutation.mutate(receiptId);
  };

  const result = pushMutation.data;
  const persisted = {
    status: persistedSyncStatus,
    updatedAt: persistedSyncStatusUpdatedAt,
  };
  // The push response stands in only until a later persisted read lands; then the
  // server's record wins, so later transitions (pending → synced) show through.
  const effectiveStatus = resolveYnabPushStatus(result, persisted);
  const mutationSucceeded =
    isPushAttemptCurrent(result, persisted) && result.operationStatus === "synced";

  const isSynced = effectiveStatus === "synced";

  return (
    <div className="space-y-3">
      <div className="flex items-center gap-3">
        <Button
          variant="outline"
          size="sm"
          onClick={handlePush}
          disabled={pushMutation.isPending || isSynced || !hasTransactions || syncStatusUnavailable}
        >
          {pushMutation.isPending ? (
            <>
              <Spinner className="mr-2 h-3 w-3" />
              Pushing to YNAB...
            </>
          ) : mutationSucceeded ? (
            "Pushed to YNAB"
          ) : isSynced ? (
            "Already pushed"
          ) : (
            "Push to YNAB"
          )}
        </Button>

        {syncStatusUnavailable && !mutationSucceeded ? (
          <span className="text-sm text-muted-foreground">Sync status unavailable</span>
        ) : <YnabSyncBadge status={effectiveStatus} />}
      </div>

      {/* aria-live region so screen readers announce push outcomes */}
      <div aria-live="polite" aria-atomic="true">
        {pushMutation.isError && (
          <Alert variant="destructive" role="alert">
            <AlertDescription>
              {extractErrorMessage(pushMutation.error) ??
                "Failed to push transactions to YNAB. Please try again."}
            </AlertDescription>
          </Alert>
        )}
        {result && result.error && (
          <Alert
            variant={
              result.operationStatus === "failed" ? "destructive" : "default"
            }
            role="alert"
          >
            <AlertDescription>{result.error}</AlertDescription>
          </Alert>
        )}

        {result &&
          !result.success &&
          result.unmappedCategories &&
          result.unmappedCategories.length > 0 && (
            <Alert variant="destructive" role="alert">
              <AlertDescription>
                Unmapped envelopes:{" "}
                {result.unmappedCategories.join(", ")}. Link them in{" "}
                <a href="/settings/ynab" className="underline">
                  YNAB Settings
                </a>
                .
              </AlertDescription>
            </Alert>
          )}

        {mutationSucceeded && result != null && result.pushedTransactions.length > 0 && (
          <div className="text-sm text-muted-foreground">
            {result.pushedTransactions.length} transaction(s) pushed
            {result.pushedTransactions.some((t) => t.subTransactionCount > 1) &&
              " with category splits"}
          </div>
        )}
      </div>
    </div>
  );
}
