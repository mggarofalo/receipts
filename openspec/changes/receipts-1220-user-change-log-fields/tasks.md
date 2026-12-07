## 1. Change log

- [x] 1.1 Record only the listed `ApplicationUser` fields in change entries (`ApplicationDbContext.AuditedUserFields`)
- [x] 1.2 Tests: password change, sign-in bookkeeping, user creation and name edit
- [x] 1.3 Record role changes as a `Roles` field (`RoleManagementService`), with a test

## 2. Existing rows

- [x] 2.1 Data migration that strips unlisted fields from `ApplicationUser` entries and deletes `Update` rows left empty
- [x] 2.2 Postgres migration test
- [x] 2.3 `docs/migrations/20261207120000_LimitUserChangeLogFields.md`
- [ ] 2.4 CI green; report ready for rehearsal and wait for the go
- [ ] 2.5 Local upgrade rehearsal

## 3. Close

- [ ] 3.1 Archive the change
