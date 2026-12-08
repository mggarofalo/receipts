## MODIFIED Requirements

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

## ADDED Requirements

### Requirement: Envelopes and occasions in the trash
The Recycle Bin SHALL NOT list trashed envelopes or occasions, which have no restore route. Every Empty trash confirmation SHALL say that trashed envelopes and occasions no longer in use are also deleted.

#### Scenario: Trashed envelope
- **WHEN** an Admin opens `/trash` while an unused envelope is trashed
- **THEN** no row shows the envelope, and the Empty trash confirmation says trashed envelopes and occasions no longer in use are also deleted
