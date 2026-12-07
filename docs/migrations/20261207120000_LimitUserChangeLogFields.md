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
