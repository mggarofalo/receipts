# Proposal

## Why

The first OpenSpec specs cover only classification, categories and envelope attribution. YNAB sync, description normalization and their supporting services have no spec. An agent changing that code has no answer key for what the system is meant to do.

This change writes baseline specs for YNAB sync and description normalization. It is one of three sibling changes:
- `baseline-specs-receipts`: receipts, money records and reporting.
- `baseline-specs-ynab-normalization` (this one): YNAB sync and description normalization.
- `baseline-specs-platform`: access control, platform, backup and operations.

## What Changes

- **Adds thirteen capabilities, every requirement ADDED.** Each describes the current behaviour of the code, checked against the code and its tests. These specs are a baseline, not a statement of intent.
- **Corrects one scenario in `envelope-attribution`.** It said "an Admin changes the default", but any signed-in user can change an item type's default envelope. The rule itself is unchanged.
- **Where the code looks wrong, the spec still states what the code does.** Each suspected bug is listed in design.md, so a later fix is a normal spec change.
- **Out of scope:**
  - Any code, OpenAPI or schema change, and any fix for the suspected bugs.
  - Other edits to the nine existing specs. `envelope-attribution` deliberately states intended behaviour that the code does not have yet. design.md lists the differences found, as information.
  - Capabilities in the two sibling changes.

`openapi/spec.yaml` does not change, and the API contract is unaffected. There is no EF migration or data backfill.

## Capabilities

### New Capabilities

- `ynab-connection`: the YNAB token, connection and health status, the rate limit, retries and the circuit breaker, budget selection, YNAB reads, account mappings and stale mappings, and the `/ynab` page frame.
- `ynab-transaction-push`: pushing a receipt's payments to YNAB as split transactions, recording each send's outcome, and the push activity views.
- `ynab-memo-sync`: matching payments to transactions already in YNAB and adding a receipt link to their memos.
- `envelope-catalog`: the envelope library, item-type default envelopes and envelope links to YNAB categories.
- `normalized-descriptions`: the canonical product identity a receipt item resolves to, its registry, lifecycle and what a receipt save does with it.
- `normalization-catalog`: the Admin catalog of distinct store descriptions, coverage, candidates and display labels.
- `normalization-catalog-operations`: previewing, approving, applying, cancelling and undoing source mappings, and the resolver that applies them to new purchases.
- `normalization-review-inbox`: the list of saved purchases whose identity needs review, and optional post-save assistance.
- `chatgpt-connection`: the optional ChatGPT sign-in, consent, credentials and the operator commands.
- `normalization-ai`: ChatGPT suggestion runs for catalog sources, what is sent to the model, and the evaluation commands.
- `organization-discovery`: the background scan that records which purchases are open to future category assistance.
- `jev-connection`: the Jev key status and check.
- `embedding-runtime`: the local ONNX embedding model, the inference queue, background vector rebuilds and embedding coverage.

### Modified Capabilities

- `envelope-attribution`: the "Default changes never move history" scenario names the actor correctly.

## Impact

- **Files added:** thirteen spec files and one spec delta under this change. They move to `openspec/specs/` when the change is archived in this PR.
- **No code, docs or contract changes.**
