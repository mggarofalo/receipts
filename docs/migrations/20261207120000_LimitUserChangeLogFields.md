# Migration: LimitUserChangeLogFields

**Migration id:** `20261207120000_LimitUserChangeLogFields`
**Date:** 2026-12-07

## What it does

The change log now records only a fixed list of user-account fields (`ApplicationDbContext.AuditedUserFields`): `Id`,
`UserName`, `Email`, `EmailConfirmed`, `PhoneNumber`, `PhoneNumberConfirmed`, `TwoFactorEnabled`, `LockoutEnabled`,
`LockoutEnd`, `FirstName`, `LastName`, `MustResetPassword` and `CreatedAt`. Earlier releases recorded every column of
`ApplicationUser`, including credential and session columns.

This migration brings stored entries in line. It changes data only; the schema is unchanged.

1. Every `audit."AuditLogs"` row with `EntityType` `ApplicationUser` that holds a field outside the list is rewritten
   to keep only listed fields. Kept fields stay in their original order with their original text.
2. `ApplicationUser` `Update` rows left with no field are deleted when the user made them or no signed-in user did
   (sign-in, token refresh, the user's own password change); new saves of that kind write no entry. A row another
   signed-in user made (an Admin's role change or password reset) is kept with an empty list, as the record that the
   Admin acted. `Create` and `Delete` rows are kept even when empty.

Role changes now write their own `Roles` field, so new role changes show which roles changed.

Rows for other entity types are not touched. Portable backups never include `AuditLogs`, so restoring a backup cannot
bring the removed values back.

## Before deploying

Run against a restored copy of production to see how many rows each step changes. Any number is fine.

```sql
SELECT count(*) FILTER (WHERE "Action" = 'Update') AS updates, count(*) AS all_user_entries
FROM audit."AuditLogs" WHERE "EntityType" = 'ApplicationUser';
```

## Rolling back

`Down` does nothing: the removed fields and rows are not restored.

The previous release runs against this database unchanged, so `scripts/rollback.cs` alone is safe. Until it is upgraded
again, the older release writes full user entries for new saves; upgrading runs nothing further, so rerun step 1 and 2
by hand (the SQL is in the migration's `Up`) if that happens.

## Rehearsal (2026-12-08)

Released v0.20.0 with a restored owner backup (24,221 rows imported), upgraded in place to the image built from this change. Backups carry no `AuditLogs`, so the run first created user entries on v0.20.0: the seeded Admin's forced reset, creating a user, editing their name, promoting and demoting them, and that user signing in and changing their password.

| Check | v0.20.0 | After upgrade |
|---|---|---|
| `ApplicationUser` rows with a field outside the list | 21 | 0 |
| Rows whose `ChangesJson` mentions `PasswordHash`, `SecurityStamp`, `RefreshToken` or `ConcurrencyStamp` | 21 | 0 |
| `Update` rows made by another user | 10 | 10 |
| `Update` rows with no actor (bookkeeping) | 5 | 0 |
| `Update` rows made by the user themself | 4 | 2 (the two left only credential fields) |
| Other entity types: count and checksum of `Id` + `ChangesJson` | 75,510 | unchanged |

On the upgraded app, two sign-ins and a password change wrote no user entries. Assigning and removing Admin each wrote one `Roles` entry ("User" to "Admin, User", and back). An Admin password reset wrote only `MustResetPassword`. `GET /api/audit/recent` answered 200, and the app logged no errors.
