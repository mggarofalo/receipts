## Why
"Push All to YNAB", "Sync All Memos", the receipts list's "Push to YNAB" and the palette's "Sync YNAB Now" send every receipt ID in one request, but both bulk endpoints refuse more than 100 IDs, so with 101 receipts nothing is pushed or synced. Both endpoints also refuse the whole list when the rate-limit estimate for all of it does not fit, so memo sync refuses at 67 receipts and a large history can never be synced.

## What Changes
- The client sends bulk push and bulk memo sync in requests of at most 100 receipt IDs, one after another, shows progress, and combines the results.
- Bulk push checks the rate-limit budget before each receipt instead of for the whole list. Once it runs short, the remaining receipts fail with the rate-limit error and no YNAB call, so pressing again later continues where it stopped.
- Bulk memo sync answers receipts whose payments are all already synced (or not in USD) without fetching from YNAB. For the rest it fetches once from the earliest date and checks the budget before each YNAB call, so a payment that matches nothing costs nothing more and a write the budget cannot cover fails with the rate-limit error.
- Matching reserves every fetched YNAB transaction already bound to any payment in the budget, so equal payments sent in different bulk requests cannot both bind one YNAB transaction.
- The client gives each bulk request a 5-minute timeout.

## Impact
- Affected specs: `ynab-transaction-push`, `ynab-memo-sync`
- Affected code: bulk push and bulk memo sync handlers, `YnabMemoSyncService`, `useYnab.ts`, `YnabBulkSyncCard.tsx`
- Bulk memo sync no longer re-checks already-synced payments for a YNAB transaction that has since vanished; single-receipt sync still does.
