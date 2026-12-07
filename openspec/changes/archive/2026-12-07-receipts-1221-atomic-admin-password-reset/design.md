# Design

## Context

`UsersController.AdminResetPassword` (Presentation) called `RemovePasswordAsync` and then `AddPasswordAsync`. Each call saves the user, and the second one runs the password validators. No password reset token provider is registered, so `ResetPasswordAsync` is not available.

## Decisions

- **Validate, then save once.** The controller runs `UserManager.PasswordValidators` on the new password first. On success it sets the hash from `UserManager.PasswordHasher`, sets `MustResetPassword` and clears the refresh token, then calls `UpdateSecurityStampAsync`, whose single save writes all of it with a new stamp. This is the same work `AddPasswordAsync` does (validate, hash, new stamp, update), done in one save. *Alternative:* register a token provider and use `ResetPasswordAsync`. Rejected: it adds a token provider the app does not otherwise need, and the reset still needs a second save for the forced-reset flag.
- **Effects after the save are unchanged.** Connection close, API key revocation and the security event still follow a successful save, in the same order.
- **Actor in metadata, not a new column.** `metadataJson` already exists on every security event, so `{"actorUserId":"…"}` needs no schema or API change. When the caller's identity is ambiguous (a JWT and an API key for different users), `RoleChangeActor.GetSubject` returns null and the event carries no metadata.
