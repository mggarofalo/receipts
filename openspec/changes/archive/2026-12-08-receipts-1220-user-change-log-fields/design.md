# Design

## Context

`ApplicationDbContext.CollectAuditEntries` writes a change entry for every tracked business entity it does not exclude. `ApplicationUser` is not excluded, and `GetFieldChanges` copies every changed property into the entry. Identity writes `ApplicationUser` on sign-in, refresh, password change, Admin reset, disable, enable and role changes.

## Goals / Non-Goals

**Goals:**
- No credential or session column of `ApplicationUser` reaches `AuditLogs`, for new writes or for rows already stored.
- Admin edits to a user's profile and status stay visible in the change log.

**Non-Goals:**
- Changing the security audit log, which already records sign-in, password and account events without the values.

## Decisions

- **An allowlist, not a denylist (Infrastructure).** `ApplicationDbContext.AuditedUserFields` names the `ApplicationUser` fields the change log records; `GetFieldChanges` drops every other field for that type. A column added to the user later stays out of the log until someone adds it to the list on purpose. *Alternative:* exclude `ApplicationUser` from the change log entirely. Rejected, because Admin edits to names, email and disable/enable would then leave no change entry.
- **Bookkeeping-only saves write nothing.** With the list applied, a sign-in or refresh changes no recorded field, so the existing "no change, no entry" rule skips it. The security audit log records sign-in; a refresh is not an audited event.
- **Role changes get their own field (Infrastructure, `RoleManagementService`).** A role change used to appear only as a stamp change on the user, which the list now drops, and the security audit log has no role event. The service therefore writes a semantic `Update` entry with a `Roles` field (sorted, comma-separated old and new roles) in the same transaction, which also records which roles changed.
- **Existing `Update` rows left empty are deleted, unless someone else made them.** A row the user made themself, or that no signed-in user made (sign-in, refresh), holds nothing after the rewrite. A row another user made is an Admin's role change or reset; it is kept, empty, as the record of who acted and when. `Create` and `Delete` rows are kept even when empty.

## Migration Plan

- **Layer:** Infrastructure (`src/Infrastructure/Migrations`). Data only; the model snapshot does not change.
- **Existing rows:** every `audit."AuditLogs"` row with `EntityType` `ApplicationUser` whose `ChangesJson` holds a field outside the list is rewritten to keep only listed fields, in their original order. `Update` rows left with an empty list are deleted unless `ChangedByUserId` is set and differs from `EntityId`. Rows for other entity types are untouched.
- **Rehearsal:** latest released container with a restored backup, users signed in and edited on the old version so `ApplicationUser` entries exist, then upgraded in place to this branch's image. Check that the migration applied, that no `ApplicationUser` entry names a removed field, that name edits remain, and that sign-in and the Audit page work. Backups do not carry `AuditLogs`, so the entries are created during the rehearsal.
- **Down:** a no-op. The removed values are not restored. The previous release runs against this database unchanged; it would write full user entries again until upgraded.
- **Note:** `docs/migrations/20261207120000_LimitUserChangeLogFields.md`.
