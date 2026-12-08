# Proposal

## Why

The Users page edit dialog held one role, prefilled with the user's first role, and `PUT /api/users/{userId}` replaced every role with that one. Editing a user who held both "Admin" and "User", even to change only a name, silently dropped one role, and which one depended on the order Identity returned them.

## What Changes

- `PUT /api/users/{userId}`: `role` becomes optional. Without it, the edit changes the profile and the disabled state and leaves roles exactly as they are. With it, the roles still become exactly that one role, as before, so existing API callers keep working.
- The edit dialog shows a checkbox per role, prefilled with every role the user holds. It saves the profile with `PUT` without `role`, then adds or removes only the roles that changed through `POST`/`DELETE /api/users/{userId}/roles/{role}`.
- **Out of scope:** the create dialog (one role for a new user), the role routes themselves, and their last-Admin rules.

`openapi/spec.yaml` makes `UpdateUserRequest.role` optional, which is not a breaking change. No EF migration or data backfill.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `user-administration`: "Edit a user" and "Users page dialogs".
