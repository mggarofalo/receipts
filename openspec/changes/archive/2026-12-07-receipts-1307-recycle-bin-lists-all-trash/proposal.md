# Proposal

## Why

RECEIPTS-1307. The Recycle Bin loads only the first 50 trashed receipts, receipt items, transactions and item templates. Its tab counts and the Empty trash confirmation count come from those loaded rows. Empty Trash then purges every eligible trashed record on the server, including the ones the page never showed. With 70 trashed receipts the page says "Receipt (50)" and the dialog says 50, and all 70 are purged.

## What Changes

- The Recycle Bin reads every page of each trashed list, as it already does for legacy categories and subcategories, so it lists every trashed record it shows a tab for. The tab counts and the confirmation count therefore cover the whole trash, not a first page.
- A list read that sees the trashed total change between pages fails instead of stitching two versions of the list, so the page never shows a silently short list.
- **Out of scope:**
  - Trashed adjustments, envelopes and occasions, which the page does not list at all (RECEIPTS-1308).
  - Server-side paging or sorting in the Recycle Bin UI.
  - Any change to what Empty Trash purges.

`openapi/spec.yaml` does not change; the client uses the existing `offset`/`limit` parameters. There is no EF migration or data backfill.

## Capabilities

### Modified Capabilities

- `trash`: the "Recycle Bin page" requirement loads every trashed record instead of the first 50.

## Impact

- `src/client/src/hooks/useReceipts.ts`, `useReceiptItems.ts`, `useTransactions.ts`, `useItemTemplates.ts`: the deleted-list hooks read all pages.
- `src/client/src/lib/query-invalidation.ts`: their query keys no longer carry paging arguments.
