# Proposal

## Why

The change log recorded every column of a user account. Sign-in, token refresh, password changes and Admin edits wrote `ApplicationUser` entries whose diffs carried the account's credential and session columns. The change log is meant to show what a person changed on an account, not those values.

## What Changes

- The change log records only a fixed set of user-account fields: id, user name, email, phone number, the confirmation and two-factor flags, the lockout fields, first and last name, the forced-reset flag and the creation time. Every other column of `ApplicationUser`, including any added later, is left out.
- A save that changes no recorded field writes no entry, as for any other record, so sign-in and token refresh stop writing `ApplicationUser` entries.
- A role change writes an `ApplicationUser` `Update` entry with a `Roles` field (old and new roles). It used to show only as a change of the account's stamps.
- An EF migration rewrites existing `ApplicationUser` change entries to keep only the recorded fields. It deletes `Update` entries left with no field, unless another signed-in user made them.
- **Out of scope:** the security audit log, change entries for other record types, and how the Audit page displays entries.

`openapi/spec.yaml` does not change. The change adds an EF migration that rewrites existing rows (no schema change).

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `change-audit-log`: the "User account changes" requirement now names the recorded fields and no longer expects sign-in and session bookkeeping to write entries.
