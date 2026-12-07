# Proposal

## Why

RECEIPTS-1367. When the server refuses a single YNAB push it answers 400 with a push-result body: `error`, `unmappedCategories`, `itemsWithoutEnvelope` and `operationStatus`. The client treats any error status as a thrown error, finds no problem-document `detail`, and shows only "Failed to push transactions to YNAB. Please try again." The unmapped-envelope alert, the per-status warnings and the failure toast are never reached. The unit tests mocked the refusal as a 200 body, which hid this.

## What Changes

- The client reads a 400 answer whose body is a push result as that push's outcome. The card shows its `error`, the unmapped envelopes and the items without an envelope; the toasts follow the push result as for any other answer.
- Any other error answer, including a 400 problem document, still shows one inline alert and no toast.
- **Out of scope:** the server's choice to answer 400 with a push result; bulk push, which already answers 200.

`openapi/spec.yaml` does not change. There is no EF migration or data backfill.

## Capabilities

### Modified Capabilities

- `ynab-transaction-push`: "Push feedback in the client" no longer covers a refused push; new "Refused push in the client" reads its 400 body.

## Impact

- `src/client/src/hooks/useYnab.ts` (`usePushYnabTransactions`) and its tests.
