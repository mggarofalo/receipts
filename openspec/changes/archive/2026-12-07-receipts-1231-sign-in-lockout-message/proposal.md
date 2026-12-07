# Proposal

## Why

A sign-in refused because the account is locked (too many wrong passwords, or disabled by an Admin) returns 401 with `error_description` "Account is locked. Try again later or contact an administrator." The Sign In page ignored it and said "Invalid email or password. Please try again.", so a locked-out user kept retrying a correct password.

## What Changes

- For a refused sign-in, the Sign In page shows the server's `error_description` when the response carries one, and the generic "Invalid email or password. Please try again." otherwise. A wrong password still reads "Invalid email or password", because that is what the server sends for both an unknown email and a wrong password.
- **Out of scope:** the server's responses, 429 and 5xx handling, and the network and timeout messages.

`openapi/spec.yaml` does not change. No EF migration or data backfill.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `authentication`: "Sign In errors".
