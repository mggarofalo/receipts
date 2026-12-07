# Proposal

## Why

The Audit page sent the picked To date as local midnight converted to UTC (`toISOString()`). The server ends the range at the next midnight in the value's own UTC offset, which for a UTC value is the next UTC midnight. West of UTC the last hours of the chosen day were dropped; east of UTC most of the day was.

## What Changes

- The Audit page sends `dateTo` as the chosen calendar date at midnight with the browser's UTC offset, for example `2026-12-05T00:00:00-05:00`, so the server's rule ends the range at the next local midnight. It uses the offset in effect at the end of that day, so a day with a daylight-saving change is still covered exactly.
- `dateFrom` is unchanged: it already sends the start of the chosen local day as an instant.
- **Out of scope:** the server's `dateTo` rule, which is already right for a value carrying a local offset, and other pages' date filters.

`openapi/spec.yaml` does not change. No EF migration or data backfill.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `change-audit-log`: adds "Audit page date range follows the local day".
