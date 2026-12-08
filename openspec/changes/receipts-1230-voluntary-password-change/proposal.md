# Proposal

## Why

The user menu and the command palette both offer "Change password", but the Change Password page redirected to `/` unless the session required a reset, so a signed-in user could not change their password from the UI. The server already accepts voluntary changes.

## What Changes

- The Change Password page accepts a voluntary change from any signed-in user. It still redirects to `/login` when no one is signed in.
- After a successful change the page goes to `/` and shows "Password changed.", for a required reset as well as a voluntary one. Previously the redirect after a required reset came from the removed guard.
- When no reset is required, the subtitle reads "Choose a new password" and a "Cancel" link returns to `/`. A required reset keeps "Required before continuing" and offers no way out.
- **Out of scope:** the server endpoint, the menu item and the palette command, which already point at the page.

`openapi/spec.yaml` does not change. No EF migration or data backfill.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `authentication`: "Change Password page".
