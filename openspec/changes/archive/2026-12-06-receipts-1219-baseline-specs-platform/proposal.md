# Proposal

## Why

The first OpenSpec specs cover only classification, categories and envelope attribution. Sign-in, user administration, the audit logs, the cross-cutting API rules, the client shell, backup and database operations have no spec. An agent changing that code has no answer key for what the system is meant to do.

This change writes baseline specs for access control, platform, backup and operations. It is one of three sibling changes:
- `baseline-specs-receipts`: receipts, money records and reporting.
- `baseline-specs-ynab-normalization`: YNAB sync and description normalization.
- `baseline-specs-platform` (this one): access control, platform, backup and operations.

## What Changes

- **Adds ten capabilities, every requirement ADDED.** Each describes the current behaviour of the code, checked against the code and its tests. These specs are a baseline, not a statement of intent.
- **Where the code looks wrong, the spec still states what the code does.** Each suspected bug is listed in design.md, so a later fix is a normal spec change.
- **Out of scope:**
  - Any code, OpenAPI or schema change, and any fix for the suspected bugs.
  - Edits to the nine existing specs.
  - Capabilities in the two sibling changes.

`openapi/spec.yaml` does not change, and the API contract is unaffected. There is no EF migration or data backfill.

## Capabilities

### New Capabilities

- `authentication`: sign-in, token refresh, sign-out, revocation, introspection, password change and the forced-reset flow, the auth rate limits and the client's signed-in guard.
- `api-keys`: creating, listing and revoking API keys, and authenticating with the `X-API-Key` header.
- `user-administration`: listing, creating, editing, disabling and re-enabling users, roles, password resets and what each does to existing sessions.
- `security-audit-log`: the record of sign-in, session, API key and account events, who may read it and how long it is kept.
- `change-audit-log`: the field-by-field record of saved changes, who may read it, and the change history views.
- `realtime-updates`: the SignalR entity hub, which change notices are sent and when, and how open pages refresh and recover.
- `api-conventions`: the error contract and its exceptions, validation, correlation IDs, the global rate limit, CORS, versioning, health, enum metadata and static client hosting.
- `app-shell`: the client route map, Admin route guard, navigation, keyboard shortcuts, theme, preferences and error pages.
- `database-operations`: configuring, migrating and seeding the database outside requests, required settings, and startup order.
- `portable-backup`: exporting and restoring the whole database as a portable SQLite file, and the offline tools.

### Modified Capabilities

None.

## Impact

- **Files added:** ten spec files under this change. They move to `openspec/specs/` when the change is archived in this PR.
- **No code, docs or contract changes.**
