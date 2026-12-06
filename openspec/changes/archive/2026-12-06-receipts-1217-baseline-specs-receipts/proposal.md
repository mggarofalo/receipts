# Proposal

## Why

The first OpenSpec specs cover only classification, categories and envelope attribution. Everything else in the app has no spec. That includes the receipts themselves, the money records on them, the reports and search. An agent changing that code has no answer key for what the system is meant to do.

This change writes baseline specs for receipts, money records and reporting. It is one of three sibling changes:
- `baseline-specs-receipts` (this one): receipts, money records and reporting.
- `baseline-specs-ynab-normalization`: YNAB sync and description normalization.
- `baseline-specs-platform`: access control, platform, backup and operations.

## What Changes

- **Adds eleven capabilities, every requirement ADDED.** Each describes the current behaviour of the code, checked against the code and its tests. These specs are a baseline, not a statement of intent.
- **Where the code looks wrong, the spec still states what the code does.** Each suspected bug is listed in design.md, so a later fix is a normal spec change.
- **Out of scope:**
  - Any code, OpenAPI or schema change, and any fix for the suspected bugs.
  - Edits to the nine existing specs.
  - Receipt photos and OCR. They were retired (see `docs/receipt-image-storage.md`), so there is nothing to specify.
  - Capabilities in the two sibling changes.

`openapi/spec.yaml` does not change, and the API contract is unaffected. There is no EF migration or data backfill.

## Capabilities

### New Capabilities

- `receipt-records`: create, read, list, edit and delete receipts, items, transactions and adjustments, including validation, precision and the Receipts list and receipt detail pages.
- `receipt-balance`: receipt arithmetic, when transactions balance, and where an imbalance is blocked, warned about or reported.
- `complete-receipt-entry`: saving a whole receipt in one call through `POST /api/receipts/complete`, with retry and conflict rules, and the New Receipt page.
- `item-templates`: named products that help enter items, with similarity and history candidates.
- `accounts-and-cards`: logical accounts, cards, the card merge and the transaction-account read.
- `occasions-and-trips`: occasion tags and the trip read model behind the receipt detail page.
- `trash`: soft delete, cascade, the deleted lists, restore and Empty Trash.
- `duplicate-detection`: the duplicate-receipt report and accepting a group as separate purchases.
- `spending-dashboard`: the dashboard endpoints and page.
- `spending-reports`: the `/api/reports/*` reports not owned elsewhere, and the Reports page.
- `purchase-search`: finding receipt items through `GET /api/search/purchases` and the Purchase history page.

### Modified Capabilities

None.

## Impact

- **Files added:** eleven spec files under this change. They move to `openspec/specs/` when the change is archived in this PR.
- **No code, docs or contract changes.**
