# Tasks

## 1. Spec

- [x] 1.1 Modify the "Recycle Bin page" requirement and validate with `openspec validate receipts-1307-recycle-bin-lists-all-trash --strict`.

## 2. Fix

- [ ] 2.1 Write failing tests: each deleted-list hook reads every page, and the Recycle Bin counts records past the first 50.
- [ ] 2.2 Make the receipt, receipt item, transaction and item template deleted-list hooks read every page with `fetchAllOffsetPages`, and drop their unused paging arguments and query-key parameters.
- [ ] 2.3 Run the client tests, lint and build.

## 3. Land

- [ ] 3.1 Archive the change on this branch and run `openspec validate --all --strict`.
