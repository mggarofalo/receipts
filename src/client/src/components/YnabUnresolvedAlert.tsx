import { Link } from "react-router";
import { Alert, AlertDescription } from "@/components/ui/alert";

/**
 * What stops a receipt from reaching YNAB, each with the place it is fixed:
 * an item with no envelope is fixed on the item, an envelope with no YNAB
 * category in YNAB Settings.
 */
export function YnabUnresolvedAlert({
  itemsWithoutEnvelope,
  unmappedEnvelopes,
}: {
  itemsWithoutEnvelope?: string[] | null;
  unmappedEnvelopes?: string[] | null;
}) {
  const items = itemsWithoutEnvelope ?? [];
  const envelopes = unmappedEnvelopes ?? [];
  return (
    <>
      {items.length > 0 && (
        <Alert variant="destructive" role="alert">
          <AlertDescription>
            No envelope: {items.join(", ")}. Choose one from the envelope
            button under each item&rsquo;s type.
          </AlertDescription>
        </Alert>
      )}
      {envelopes.length > 0 && (
        <Alert variant="destructive" role="alert">
          <AlertDescription>
            Unmapped envelopes: {envelopes.join(", ")}. Link them in{" "}
            <Link to="/settings/ynab" className="underline">
              YNAB Settings
            </Link>
            .
          </AlertDescription>
        </Alert>
      )}
    </>
  );
}
