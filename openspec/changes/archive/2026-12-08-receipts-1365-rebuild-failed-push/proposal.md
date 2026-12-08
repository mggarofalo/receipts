## Why
When YNAB definitely rejects a push, the record becomes `failed` but keeps its saved request, and every retry re-sends that same request with the old account and categories. If the rejection came from a wrong or deleted YNAB account or category, fixing the mapping in Receipts changes nothing and the payment stays `failed` for good.

## What Changes
- A retry of a `failed` push builds its request from the current receipt and mappings, and saves it in place of the old one. A definite rejection proves nothing reached YNAB, so the new request cannot duplicate anything.
- This applies only while nothing from the receipt is in YNAB. Once another payment of the receipt is sent, a `failed` payment keeps its saved request, because a fresh split of the receipt cannot complement the category amounts that payment already sent.
- The rebuilt request keeps the record's import ID and memo reference, so the lookup before each retry still finds an earlier send.
- `pending` and `unknown` records still re-send or look up their saved request unchanged.

## Impact
- Affected specs: `ynab-transaction-push`
- Affected code: `PushYnabTransactionsCommandHandler`, `YnabSyncRecordService.PreparePushOperationAsync`, `YnabSyncRecordRepository`
