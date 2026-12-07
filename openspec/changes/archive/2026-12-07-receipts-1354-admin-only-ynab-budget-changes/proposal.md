# Proposal

## Why

The YNAB budget selection is one setting for the whole installation, and deleting previous-budget mappings permanently removes every account mapping and envelope link of the other budgets. Both endpoints accepted any signed-in caller, including a `User` and any API key. Changing either one is an administrative act.

## What Changes

- `PUT /api/ynab/settings/budget` and `DELETE /api/ynab/stale-mappings` require the Admin role, like other admin-only routes: a signed-in caller without it gets 403 with no body.
- The YNAB settings page shows the budget selector disabled for a non-Admin, and replaces the "Delete previous-budget mappings" button with a note that an Admin can delete them.
- `openapi/spec.yaml` declares the 403 on both operations. Adding a response is compatible.
- **Out of scope:** the other YNAB endpoints (reads, mapping edits, pushes), and whether the delete should ask for confirmation or become a soft delete.

No EF migration or data backfill.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `ynab-connection`: the role requirement (renamed "Who may use the connection endpoints"), the two settings-page requirements, and a new requirement for the banner a non-Admin sees.
