## Why
"Push All to YNAB", "Sync All Memos", the receipts list's "Push to YNAB" and the palette's "Sync YNAB Now" send every receipt ID in one request, but both bulk endpoints refuse more than 100 IDs, so with 101 receipts nothing is pushed or synced. Both endpoints also refuse the whole list when the rate-limit estimate for all of it does not fit, so memo sync refuses at 67 receipts and a large history can never be synced.

## What Changes
- The client sends bulk push and bulk memo sync in requests of at most 100 receipt IDs, one after another, shows progress, and combines the results.
- Bulk push checks the rate-limit budget before each receipt instead of for the whole list. Once it runs short, the remaining receipts fail with the rate-limit error and no YNAB call, so pressing again later continues where it stopped.
- Bulk memo sync answers receipts whose payments are all already synced (or not in USD) without fetching from YNAB. It admits as many of the other receipts as the budget covers and fails the rest with the rate-limit error and no YNAB call.

## Impact
- Affected specs: `ynab-transaction-push`, `ynab-memo-sync`
- Affected code: bulk push and bulk memo sync handlers, `YnabMemoSyncService`, `useYnab.ts`, `YnabBulkSyncCard.tsx`
- Bulk memo sync no longer re-checks already-synced payments for a YNAB transaction that has since vanished; single-receipt sync still does.
