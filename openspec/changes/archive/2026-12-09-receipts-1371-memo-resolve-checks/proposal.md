## Why
`POST /api/ynab/sync-memos/resolve` binds a payment to whatever YNAB transaction id the caller sends. Two payments can share one YNAB transaction, or a payment can be bound to an unrelated one. A bound memo record counts as already in YNAB, so the payment is skipped by every push and its spending never reaches YNAB.

## What Changes
- Resolve checks the chosen transaction before writing: it must be in the YNAB account the payment's account maps to, carry the payment's amount, and not be bound to another payment. Any failure is refused with a reason and nothing is written. There is no override.
- A payment whose account does not map to exactly one YNAB account is answered `failed`, the same as the automatic path.

## Impact
- Affected specs: `ynab-memo-sync`
- Affected code: `YnabMemoSyncService.ResolveMemoSyncAsync`, reusing `YnabBindingCheck`
