## Why
When a push is `unknown` and the retry's lookup cannot find its memo reference, the record stays `unknown` for good. No endpoint settles it, memo sync ignores a match while the push is `unknown`, the receipt reads "Needs Review" forever, and the client re-reads its status every 10 seconds while it is shown.

## What Changes
- A new read lists a receipt's payments whose push is `unknown`, each with YNAB candidates in the saved account with the saved amount.
- "It's in YNAB" binds such a payment to a YNAB transaction, after checking the account, the amount and that no other payment is bound to it.
- "Not in YNAB" marks it `failed`, so the next push rebuilds it (it still looks the earlier send up first).
- The receipt detail YNAB card offers both actions for each payment that needs review.
- The client stops polling for `unknown`; only `pending` is re-read every 10 seconds.

## Impact
- Affected specs: `ynab-transaction-push`
- Affected code: YNAB controller and OpenAPI spec, new push-review query and commands, `YnabSyncRecordService` and repository, `useYnab.ts`, `YnabPushButton.tsx`
