import { useState } from "react";
import {
  useMarkYnabPushInYnab,
  useMarkYnabPushNotInYnab,
  useYnabPushReviews,
  type YnabPushReview,
} from "@/hooks/useYnab";
import { Alert, AlertDescription } from "@/components/ui/alert";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Spinner } from "@/components/ui/spinner";
import { extractErrorMessage } from "@/lib/problem-details";
import { formatCurrency } from "@/lib/format";

const fromMilliunits = (amount: number) => formatCurrency(amount / 1000);

/**
 * Lists the receipt's payments whose YNAB push outcome is unknown and lets a person
 * settle each one after checking YNAB: bind it to the YNAB transaction that holds it,
 * or mark it as never sent so the next push rebuilds it.
 */
export function YnabPushReviewPanel({ receiptId }: { receiptId: string }) {
  const reviews = useYnabPushReviews(receiptId);

  if (reviews.isLoading) {
    return (
      <p className="text-sm text-muted-foreground">
        <Spinner className="mr-2 inline h-3 w-3" />
        Loading payments that need review...
      </p>
    );
  }
  if (reviews.isError) {
    return (
      <Alert variant="destructive" role="alert">
        <AlertDescription>
          {extractErrorMessage(reviews.error) ??
            "Could not load the payments that need review."}
        </AlertDescription>
      </Alert>
    );
  }
  if (!reviews.data?.length) return null;

  return (
    <section aria-labelledby="ynab-push-review-heading" className="space-y-3">
      <div className="space-y-1">
        <h4 id="ynab-push-review-heading" className="text-sm font-semibold">
          Needs review
        </h4>
        <p className="text-sm text-muted-foreground">
          YNAB may or may not have these payments. Check YNAB, then settle each
          one.
        </p>
      </div>
      <ul className="space-y-3">
        {reviews.data.map((review) => (
          <li key={review.localTransactionId}>
            <YnabPushReviewItem review={review} />
          </li>
        ))}
      </ul>
    </section>
  );
}

function YnabPushReviewItem({ review }: { review: YnabPushReview }) {
  const inYnab = useMarkYnabPushInYnab();
  const notInYnab = useMarkYnabPushNotInYnab();
  const [typedId, setTypedId] = useState("");
  const [confirmOpen, setConfirmOpen] = useState(false);
  const busy = inYnab.isPending || notInYnab.isPending;
  const outcome = inYnab.data ?? notInYnab.data;
  const refusal =
    (outcome && !outcome.resolved ? outcome.error : undefined) ??
    extractErrorMessage(inYnab.error ?? notInYnab.error);
  // Each action clears the other's outcome, so the alert always describes the latest one.
  const markInYnab = (ynabTransactionId: string) => {
    notInYnab.reset();
    inYnab.mutate({
      localTransactionId: review.localTransactionId,
      ynabTransactionId,
    });
  };
  const markNotInYnab = () => {
    inYnab.reset();
    notInYnab.mutate({ localTransactionId: review.localTransactionId });
  };

  return (
    <div className="space-y-2 rounded-md border p-3">
      <div className="text-sm">
        <span className="font-medium">{review.date}</span>{" "}
        <span>{fromMilliunits(review.amount)}</span>
        {review.error && (
          <p className="text-muted-foreground">{review.error}</p>
        )}
      </div>

      {review.candidates === null || review.candidates === undefined ? (
        <p className="text-sm text-muted-foreground">
          YNAB could not be read for matching transactions.
        </p>
      ) : review.candidates.length === 0 ? (
        <p className="text-sm text-muted-foreground">
          No matching YNAB transaction found.
        </p>
      ) : (
        <ul className="space-y-1">
          {review.candidates.map((candidate) => (
            <li
              key={candidate.id}
              className="flex flex-wrap items-center gap-2 text-sm"
            >
              <span>
                {candidate.date} {fromMilliunits(candidate.amount)}
                {candidate.payeeName ? ` · ${candidate.payeeName}` : ""}
              </span>
              <Button
                size="sm"
                variant="outline"
                disabled={busy}
                onClick={() => markInYnab(candidate.id)}
              >
                It's in YNAB
              </Button>
            </li>
          ))}
        </ul>
      )}

      <form
        className="flex flex-wrap items-center gap-2"
        onSubmit={(event) => {
          event.preventDefault();
          if (typedId.trim()) markInYnab(typedId.trim());
        }}
      >
        <Input
          aria-label="YNAB transaction ID"
          placeholder="YNAB transaction ID"
          value={typedId}
          onChange={(event) => setTypedId(event.target.value)}
          className="h-8 w-64"
          maxLength={256}
        />
        <Button
          type="submit"
          size="sm"
          variant="outline"
          disabled={busy || !typedId.trim()}
        >
          It's in YNAB
        </Button>
        <Button
          type="button"
          size="sm"
          variant="ghost"
          disabled={busy}
          onClick={() => setConfirmOpen(true)}
        >
          Not in YNAB
        </Button>
      </form>

      {refusal && (
        <Alert variant="destructive" role="alert">
          <AlertDescription>{refusal}</AlertDescription>
        </Alert>
      )}

      <AlertDialog open={confirmOpen} onOpenChange={setConfirmOpen}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Mark as not in YNAB?</AlertDialogTitle>
            <AlertDialogDescription>
              YNAB is checked for the earlier send first. If it is not found,
              the next push may create a new transaction, which would be a
              duplicate if YNAB holds it under a changed reference.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction onClick={markNotInYnab}>
              Not in YNAB
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}
