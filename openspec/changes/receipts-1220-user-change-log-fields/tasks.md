## 1. Change log

- [ ] 1.1 Record only the listed `ApplicationUser` fields in change entries (`ApplicationDbContext.AuditedUserFields`)
- [ ] 1.2 Tests: password change, sign-in bookkeeping, user creation and name edit

## 2. Existing rows

- [ ] 2.1 Data migration that strips unlisted fields from `ApplicationUser` entries and deletes `Update` rows left empty
- [ ] 2.2 Postgres migration test
- [ ] 2.3 `docs/migrations/<migration-id>.md`
- [ ] 2.4 CI green; report ready for rehearsal and wait for the go
- [ ] 2.5 Local upgrade rehearsal

## 3. Close

- [ ] 3.1 Archive the change
