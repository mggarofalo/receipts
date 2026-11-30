import { type ReceiptYnabSyncStatusValue } from "@/hooks/useYnab";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { Separator } from "@/components/ui/separator";
import { YnabPushButton } from "@/components/YnabPushButton";
import { YnabMemoSyncContent } from "@/components/YnabMemoSyncContent";
import { YnabSplitComparisonContent } from "@/components/YnabSplitComparisonContent";

interface YnabReceiptCardProps {
  receiptId: string;
  hasTransactions: boolean;
  isAvailable: boolean;
  isUnavailable?: boolean;
  syncStatusUnavailable?: boolean;
  persistedSyncStatus?: ReceiptYnabSyncStatusValue;
  persistedSyncStatusUpdatedAt?: number;
}

/**
 * The receipt-level home for every YNAB workflow. The outer gate prevents
 * child controls and YNAB-dependent queries from rendering until both the
 * integration and its selected budget are available.
 */
export function YnabReceiptCard({
  receiptId,
  hasTransactions,
  isAvailable,
  isUnavailable = false,
  syncStatusUnavailable = false,
  persistedSyncStatus,
  persistedSyncStatusUpdatedAt,
}: YnabReceiptCardProps) {
  if (!isAvailable) return null;

  return (
    <Card>
      <CardHeader>
        <CardTitle>YNAB</CardTitle>
        <CardDescription>
          Push this receipt, link transaction memos, and compare its category
          splits with YNAB.
        </CardDescription>
      </CardHeader>
      <CardContent>
        <fieldset disabled={isUnavailable} className="min-w-0 space-y-5">
          <section aria-labelledby="ynab-transaction-sync-heading">
            <div className="mb-3 space-y-1">
              <h3
                id="ynab-transaction-sync-heading"
                className="text-base font-semibold"
              >
                Transaction sync
              </h3>
              <p className="text-sm text-muted-foreground">
                Push this receipt’s transactions to YNAB with category splits.
              </p>
            </div>
            <YnabPushButton
              receiptId={receiptId}
              hasTransactions={hasTransactions}
              persistedSyncStatus={persistedSyncStatus}
              persistedSyncStatusUpdatedAt={persistedSyncStatusUpdatedAt}
              syncStatusUnavailable={syncStatusUnavailable}
            />
          </section>

          <Separator />
          <YnabMemoSyncContent receiptId={receiptId} disabled={isUnavailable} />
          <Separator />
          <YnabSplitComparisonContent receiptId={receiptId} />
        </fieldset>
      </CardContent>
    </Card>
  );
}
