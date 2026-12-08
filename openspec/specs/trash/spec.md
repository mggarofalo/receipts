# trash Specification

## Purpose

Defines the trash: how a deleted record stays restorable, how a delete cascades to the records a receipt or legacy category owns, how trashed records are listed and restored, and how an Admin empties the trash for good. It covers receipts, receipt items, transactions, adjustments, item templates, legacy categories and legacy subcategories, and the Recycle Bin page at `/trash`. The delete call on each entity belongs to `receipt-records`. The audit log page belongs to `change-audit-log`. Duplicate acceptances that survive the trash belong to `duplicate-detection`.

## Requirements

### Requirement: Delete moves a record to the trash
Deleting a receipt, receipt item, transaction, adjustment, item template, legacy category, legacy subcategory, envelope or occasion SHALL soft-delete it. The record SHALL get a deletion time and the deleting user or API key. It SHALL disappear from every normal list, lookup and report, and SHALL stay in the database until Empty Trash removes it.

#### Scenario: Deleted receipt is hidden
- **WHEN** a user deletes receipt R
- **THEN** `GET /api/receipts/{id}` for R returns 404
- **AND** R appears in `GET /api/receipts/deleted`

### Requirement: Delete cascades to owned records
Deleting a receipt SHALL also trash its live receipt items, transactions and adjustments, and the YNAB sync records of those transactions. Deleting a legacy category SHALL also trash its live subcategories. Each cascaded record SHALL be marked as trashed by its parent. A child that was already in the trash before the parent was deleted SHALL keep its own deletion and SHALL NOT be marked as trashed by the parent.

#### Scenario: Receipt delete cascades
- **WHEN** a user deletes a receipt with 3 items, 1 transaction and 1 adjustment
- **THEN** all 5 children are trashed together with the receipt

#### Scenario: Earlier deletion is kept separate
- **WHEN** item I was deleted on its own, and later its receipt R is deleted
- **THEN** I keeps its own deletion and is not marked as trashed by R

### Requirement: List trashed records
`GET /api/{entity}/deleted` for receipts, receipt-items, transactions, adjustments, categories, subcategories and item-templates SHALL return a page of trashed records with `data`, `total`, `offset` and `limit`. Any authenticated caller SHALL be allowed. `offset` SHALL default to 0 and `limit` to 50, with `limit` between 1 and 500. `sortBy` SHALL be one of that entity's sortable columns and `sortDirection` SHALL be `asc` or `desc`. A bad value SHALL return 400 with a `detail`.

#### Scenario: Default page
- **WHEN** a user calls `GET /api/receipts/deleted` with no parameters and 70 receipts are trashed
- **THEN** the server returns 200 with 50 receipts, newest date first, and `total` 70

#### Scenario: Limit too large
- **WHEN** a user calls `GET /api/transactions/deleted?limit=501`
- **THEN** the server returns 400 with `detail` "limit must be between 1 and 500"

### Requirement: Cascaded children in trashed lists
The receipt item, transaction and adjustment lists SHALL leave out records trashed by their receipt's delete. The subcategory list SHALL include subcategories trashed by their category's delete.

#### Scenario: Cascaded subcategory listed
- **WHEN** a legacy category with 2 subcategories is deleted
- **THEN** `GET /api/subcategories/deleted` lists both subcategories

#### Scenario: Cascaded item not listed
- **WHEN** a receipt with 2 items is deleted
- **THEN** `GET /api/receipt-items/deleted` does not list those 2 items

### Requirement: Restore a trashed record
`POST /api/{entity}/{id}/restore` SHALL clear the deletion of a trashed receipt, receipt item, transaction, adjustment, legacy category, legacy subcategory or item template, and return 204. Any authenticated caller SHALL be allowed. An id that does not exist, or a record that is not in the trash, SHALL return a bodiless 404. A successful restore SHALL publish an updated-entity notification for that record.

#### Scenario: Restore a transaction
- **WHEN** a user restores a trashed transaction whose receipt is live
- **THEN** the server returns 204 and the transaction appears in its receipt again

#### Scenario: Record not in the trash
- **WHEN** a user restores a receipt that is live
- **THEN** the server returns 404 with no body

### Requirement: Receipt restore brings back what it trashed
Restoring a receipt SHALL also restore every item, transaction and adjustment that its delete trashed, and the YNAB sync records those transactions trashed. Records deleted on their own before the receipt was deleted SHALL stay in the trash.

#### Scenario: Round trip
- **WHEN** a receipt with 3 items is deleted and then restored
- **THEN** all 3 items are live again

#### Scenario: Separately deleted item stays trashed
- **WHEN** item I was deleted on its own, then its receipt was deleted and restored
- **THEN** I is still in the trash

### Requirement: A child needs a live receipt
Restoring a receipt item, transaction or adjustment whose receipt is in the trash SHALL return 409 with `detail` "The receipt is no longer active. Restore or reload it before adding or restoring its children." Nothing SHALL change.

#### Scenario: Item under a trashed receipt
- **WHEN** a user restores item I while its receipt R is in the trash
- **THEN** the server returns 409 with that `detail`, and I stays in the trash

### Requirement: Transaction restore brings back its sync records
Restoring a transaction SHALL also restore the YNAB sync records its delete trashed, so a restored transaction keeps its push history. Sync records deleted on their own SHALL stay deleted.

#### Scenario: Pushed transaction round trip
- **WHEN** a transaction that was pushed to YNAB is deleted and then restored
- **THEN** its sync record is live again and the transaction is not treated as never pushed

### Requirement: Legacy category restore
Restoring a legacy category SHALL also restore the subcategories its delete trashed. If a live category already has the same name, the restore SHALL return 409 with `detail` "Cannot restore this category because an active category named '<name>' already exists." and change nothing.

#### Scenario: Category with its subcategories
- **WHEN** a category with 2 subcategories is deleted and then restored
- **THEN** the category and both subcategories are live again

#### Scenario: Name taken
- **WHEN** category "Food" is trashed, a new category "Food" is created, and the user restores the trashed one
- **THEN** the server returns 409 with a `detail` naming "Food"

### Requirement: Legacy subcategory restore
Restoring a subcategory whose category is in the trash SHALL return 409 with `detail` "Cannot restore — its category '<name>' is in the trash. Restore the category first." and a `categoryId` extension holding the category's id. If a live subcategory in the same category already has the same name, the restore SHALL return 409 with `detail` "Cannot restore this subcategory because an active subcategory named '<name>' already exists in this category."

#### Scenario: Parent in the trash
- **WHEN** a user restores subcategory "Milk" while its category "Dairy" is in the trash
- **THEN** the server returns 409 with that `detail` and `categoryId` set to Dairy's id

### Requirement: Item template restore
Restoring an item template SHALL return 409 with `detail` "Cannot restore this item template because an active template named '<name>' already exists." when a live template already has its name.

#### Scenario: Template name taken
- **WHEN** template "Bananas" is trashed, a new "Bananas" is created, and the user restores the trashed one
- **THEN** the server returns 409 and the trashed template stays in the trash

### Requirement: Trash actions in the audit log
Each soft delete SHALL write a `Delete` audit entry for every trashed record, cascaded children included. Each restore SHALL write a `Restore` audit entry for every restored record. YNAB sync records SHALL NOT get audit entries; for duplicate acceptances see `duplicate-detection`. Empty Trash SHALL write no audit entries.

#### Scenario: Cascaded delete is audited
- **WHEN** a user deletes a receipt with 2 items
- **THEN** the audit log has 3 `Delete` entries: one for the receipt and one per item

#### Scenario: Empty Trash is not audited
- **WHEN** an Admin empties the trash
- **THEN** no audit entry records the permanent deletion

### Requirement: Empty Trash is Admin-only
`POST /api/trash/purge` SHALL be available only to Admins. Any other authenticated caller SHALL receive 403. It SHALL permanently delete eligible trashed receipts, receipt items, transactions, adjustments, YNAB sync records, un-accepted duplicate acceptances, item templates, envelopes, occasions, legacy categories and legacy subcategories in one transaction. It SHALL never delete a live record.

#### Scenario: Non-admin
- **WHEN** a User calls `POST /api/trash/purge`
- **THEN** the server returns 403 and nothing is deleted

#### Scenario: Plain purge
- **WHEN** an Admin empties a trash that holds one trashed item template and nothing else
- **THEN** the template is permanently deleted

### Requirement: Empty Trash keeps classification history
A receipt is kept when any of its items, live or trashed, has a category assignment. Empty Trash SHALL keep that receipt's trashed records: the receipt itself, its items, transactions, adjustments, the sync records of its transactions and its duplicate acceptances. It SHALL also keep every receipt joined to a kept receipt through any duplicate-acceptance record, active or undone, transitively. Kept records SHALL stay restorable.

#### Scenario: Classified receipt kept
- **WHEN** an Admin empties the trash and a trashed receipt has a classified item
- **THEN** the receipt and its trashed children stay in the trash and can still be restored

#### Scenario: Duplicate partner kept
- **WHEN** a kept receipt A has an accepted duplicate pair with trashed receipt B
- **THEN** B also stays in the trash

#### Scenario: Undone pair still joins
- **WHEN** a kept receipt A had a pair with trashed receipt B that a user later undid
- **THEN** B also stays in the trash

### Requirement: Empty Trash keeps a receipt with an unpurged transaction
Empty Trash SHALL keep a trashed receipt whole when it still has a transaction that this purge does not remove. That includes a live transaction, or one trashed after the purge chose its transactions. The receipt's trashed children and its duplicate partners SHALL stay with it.

#### Scenario: Live transaction under a trashed receipt
- **WHEN** an Admin empties the trash and trashed receipt R still has a live transaction
- **THEN** R, its trashed items and its trashed partners stay in the trash

### Requirement: Empty Trash keeps a category with live subcategories
Empty Trash SHALL keep a trashed legacy category that still has a live subcategory. Trashed subcategories SHALL be purged when their category is live or is being purged. A category with only trashed subcategories SHALL be purged with them.

#### Scenario: Live subcategory under a trashed category
- **WHEN** an Admin empties the trash and trashed category C has a live subcategory
- **THEN** C stays in the trash and its live subcategory is untouched

### Requirement: Empty Trash keeps referenced envelopes and occasions
Empty Trash SHALL keep a trashed envelope that any receipt item, receipt or item-type default still references. It SHALL keep a trashed occasion that any receipt item or receipt still references.

#### Scenario: Referenced envelope
- **WHEN** a trashed envelope is still the paid-from envelope of a trashed receipt that is kept
- **THEN** the envelope stays in the trash

### Requirement: Empty Trash result
When Empty Trash keeps any record, it SHALL return 200 with `retainedReceipts`, `retainedItems`, `retainedRecords` and `reason`. `retainedRecords` SHALL count the kept receipts and their kept trashed records, plus kept categories. Kept envelopes, kept occasions and trashed subcategories left behind SHALL NOT be counted. When none of the counted records is kept it SHALL return 204.

#### Scenario: Nothing kept
- **WHEN** an Admin empties a trash with nothing to keep
- **THEN** the server returns 204

#### Scenario: Only an envelope kept
- **WHEN** an Admin empties the trash and the only record kept is a referenced envelope
- **THEN** the server returns 204

### Requirement: Empty Trash notifications
After Empty Trash, the server SHALL publish a deleted-collection notification for receipts, receipt items, transactions, adjustments, accounts, categories, subcategories and item templates, whatever the status code.

#### Scenario: Lists refresh
- **WHEN** an Admin empties the trash
- **THEN** connected clients receive deleted notifications for those eight collections

### Requirement: Empty Trash reason
`reason` SHALL join one sentence per cause that applied. Kept history: "Receipts with classification history and their linked records stay in trash to preserve history. They can still be restored." Kept by a transaction: "Receipts still linked to a transaction that was not emptied stay in trash with their records. Restore the receipt to recover it." Kept categories: "Categories that still have active subcategories stay in trash so those subcategories are kept. Restore the category to keep both."

#### Scenario: Something kept
- **WHEN** an Admin empties the trash and one category with a live subcategory is kept
- **THEN** the server returns 200 with `retainedRecords` 1 and the category sentence as `reason`

### Requirement: Restore and Empty Trash do not interleave
Restore and Empty Trash SHALL NOT both act on the same record. A restore of a record that a concurrent Empty Trash removes SHALL return 404. A record whose restore commits before the purge decides what to remove SHALL survive the purge as a live record.

#### Scenario: Restore during purge
- **WHEN** a user restores transaction T while an Empty Trash that removes T is running
- **THEN** the restore returns 404 and T is gone

#### Scenario: Restore wins
- **WHEN** a restore of transaction T commits before a concurrent Empty Trash decides what to remove
- **THEN** T is live after the purge

### Requirement: Recycle Bin page
The client SHALL serve the Recycle Bin at `/trash` to Admins only, with a "Trash" nav entry and a "Go to Trash" command. It SHALL load every trashed receipt, receipt item, transaction, adjustment, item template, legacy category and legacy subcategory, page by page. It SHALL show an "All (n)" tab and one counted tab per group: "Receipt", "Receipt Item", "Transaction", "Adjustment", "Item Template" and "Legacy categories". With none it SHALL show "No deleted items found."

#### Scenario: Group tabs
- **WHEN** an Admin opens `/trash` with 2 trashed receipts and 1 trashed transaction
- **THEN** the tabs read "All (3)", "Receipt (2)" and "Transaction (1)"

#### Scenario: More trashed records than one page
- **WHEN** an Admin opens `/trash` with 70 trashed receipts
- **THEN** the page lists all 70, the tab reads "Receipt (70)"
- **AND** the Empty trash confirmation says "70 items currently listed"

#### Scenario: Only an adjustment is trashed
- **WHEN** an Admin opens `/trash` and the only trashed record is an adjustment deleted on its own
- **THEN** the tabs read "All (1)" and "Adjustment (1)", the row has a Restore button, and Empty trash is enabled

### Requirement: Recycle Bin rows
Each Recycle Bin row SHALL show the entity type, a shortened id with the full id on hover, a detail label and a Restore button. The label SHALL be "<location> - <date>" for a receipt, "<description> (<code or N/A>)" for a receipt item, "<amount> - <date>" for a transaction, "<type> - <amount>" for an adjustment, and the name for a template, category or subcategory.

#### Scenario: Rows and labels
- **WHEN** an Admin opens `/trash` with a trashed receipt from "Costco" on 2026-01-05 and a trashed item "MILK" with no code
- **THEN** the rows read "Costco - 2026-01-05" and "MILK (N/A)"

#### Scenario: Adjustment label
- **WHEN** an Admin opens `/trash` with a trashed "Discount" adjustment of -5.00
- **THEN** its row reads "Discount - -$5.00"

#### Scenario: Legacy category note
- **WHEN** the trash holds a legacy category
- **THEN** the page explains that legacy category records appear here because Empty trash removes them, and that archived categories are managed in the Categories tree

#### Scenario: Non-admin
- **WHEN** a User opens `/trash`
- **THEN** the client redirects to `/` and the Recycle Bin is not shown

### Requirement: Restore from the Recycle Bin
Clicking Restore SHALL call that entity's restore route. While it runs, the Restore buttons for that entity type SHALL show "Restoring..." and be disabled. On success the client SHALL show a toast such as "Receipt restored" and refresh the affected lists.

#### Scenario: Restore a receipt
- **WHEN** an Admin clicks Restore on a trashed receipt
- **THEN** the client shows "Receipt restored" and the receipt leaves the list

### Requirement: Empty trash from the Recycle Bin
The "Empty trash" button SHALL be disabled when no records are listed, when any trashed-record list failed to load, or when a purge is running. It SHALL open a confirmation that names how many items are listed and warns that some may be kept, that linked records not shown may also be deleted, that trashed envelopes and occasions no longer in use are also deleted, and that the action cannot be undone. Confirming SHALL call `POST /api/trash/purge`, and the button SHALL read "Emptying…" meanwhile.

#### Scenario: Confirm empty trash
- **WHEN** an Admin clicks "Empty trash" with 5 records listed and confirms
- **THEN** the client calls `POST /api/trash/purge`

#### Scenario: A list failed to load
- **WHEN** the trashed receipts list failed to load and 3 trashed transactions are listed
- **THEN** the "Empty trash" button is disabled

### Requirement: Empty Trash from the command palette
For Admins, the "Empty Trash" command SHALL open its own confirmation titled "Empty Trash?". It SHALL say that eligible items will be permanently deleted, that trashed envelopes and occasions no longer in use are also deleted, and that receipts with classification history and their linked records stay in trash and can be restored. It SHALL give no item count. Confirming SHALL call `POST /api/trash/purge`.

#### Scenario: Empty from the palette
- **WHEN** an Admin runs "Empty Trash" from the command palette and confirms
- **THEN** the client calls `POST /api/trash/purge` without showing an item count

### Requirement: Empty trash outcome in the client
On 204 the client SHALL show "Trash emptied successfully". On 200 it SHALL show "<retainedRecords> records kept in trash. <reason>". Either way it SHALL refresh the trashed lists.

#### Scenario: Partial purge
- **WHEN** an Admin confirms Empty trash and the server keeps 4 records
- **THEN** the client shows "4 records kept in trash." followed by the server's reason

### Requirement: Recycle Bin loading and errors
While any trashed-record list loads, the page SHALL show a skeleton. If a list fails and no records are available, it SHALL show "Couldn't load the recycle bin" with a Retry button that refetches every list. If a list fails but other lists have records, it SHALL keep showing those records and SHALL show an alert, with a Retry button that refetches every list, saying that some deleted items couldn't load. When the failure was the trash changing mid-read, the alert SHALL say so.

#### Scenario: One list fails during refetch
- **WHEN** the transactions list fails to refetch while receipts are loaded
- **THEN** the page keeps showing the receipts
- **AND** it shows an alert with a Retry button

#### Scenario: Trash changed while loading
- **WHEN** the trashed receipts read fails because the trash changed between pages, and trashed transactions are loaded
- **THEN** the alert reads "The trash changed while it was loading. Reload to see the current list."

### Requirement: Recycle Bin reads a consistent trash
When the trashed `total` a list endpoint reports changes between the pages of one read, the Recycle Bin SHALL fail that read instead of combining two versions of the list.

#### Scenario: Trash changes mid-read
- **WHEN** a receipt is trashed while the Recycle Bin is reading the second page of trashed receipts
- **THEN** that read fails, and the page does not show a list that skips or repeats a receipt

### Requirement: Envelopes and occasions in the trash
The Recycle Bin SHALL NOT list trashed envelopes or occasions, which have no restore route. Every Empty trash confirmation SHALL say that trashed envelopes and occasions no longer in use are also deleted.

#### Scenario: Trashed envelope
- **WHEN** an Admin opens `/trash` while an unused envelope is trashed
- **THEN** no row shows the envelope, and the Empty trash confirmation says trashed envelopes and occasions no longer in use are also deleted
