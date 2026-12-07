# Proposal

## Why

An Admin password reset removed the user's password and then set the new one in a separate save. When ASP.NET Identity rejected the new password, the reset returned 400 with the old password already gone, and the user could no longer sign in. A reset should change everything or nothing.

The security event for an Admin reset also names only the affected user, so neither audit log says which Admin acted when the change log has no entry for the reset.

## What Changes

- `POST /api/users/{userId}/reset-password` checks the new password against Identity's password rules before changing anything. A rejected password returns 400 and leaves the user's password, sessions, API keys and connections as they were.
- An accepted password, the forced-reset flag, the cleared refresh token and the new security stamp are written in one save.
- The security events an Admin causes (`UserRegistered`, `AccountDisabled`, `AccountEnabled`, `PasswordChanged`) carry the Admin's user id in `metadataJson` as `actorUserId`.
- **Out of scope:** the user's own password change, the request validator's 8-character minimum, and the change log.

`openapi/spec.yaml` does not change. No EF migration or data backfill.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `user-administration`: "Admin password reset" and "Rejected reset password" now say the reset is all-or-nothing.
- `security-audit-log`: adds "Acting Admin on account administration events".
