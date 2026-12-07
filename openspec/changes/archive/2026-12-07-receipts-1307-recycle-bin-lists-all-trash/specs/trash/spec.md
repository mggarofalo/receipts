## MODIFIED Requirements

### Requirement: Recycle Bin page
The client SHALL serve the Recycle Bin at `/trash` to Admins only, with a "Trash" navigation entry and a "Go to Trash" command for Admins. The page SHALL load every trashed receipt, receipt item, transaction, item template, legacy category and legacy subcategory, page by page. It SHALL show an "All (n)" tab and one counted tab per group: "Receipt", "Receipt Item", "Transaction", "Item Template" and "Legacy categories". With no trashed records it SHALL show "No deleted items found."

#### Scenario: Group tabs
- **WHEN** an Admin opens `/trash` with 2 trashed receipts and 1 trashed transaction
- **THEN** the tabs read "All (3)", "Receipt (2)" and "Transaction (1)"

#### Scenario: More trashed records than one page
- **WHEN** an Admin opens `/trash` with 70 trashed receipts
- **THEN** the page lists all 70, the tab reads "Receipt (70)"
- **AND** the Empty trash confirmation says "70 items currently listed"

### Requirement: Empty trash from the Recycle Bin
The "Empty trash" button SHALL be disabled when no records are listed, when any trashed-record list failed to load, or when a purge is running. It SHALL open a confirmation that names how many items are listed and warns that some may be kept, that linked records not shown may also be deleted, and that the action cannot be undone. Confirming SHALL call `POST /api/trash/purge`, and the button SHALL read "Emptying…" meanwhile.

#### Scenario: Confirm empty trash
- **WHEN** an Admin clicks "Empty trash" with 5 records listed and confirms
- **THEN** the client calls `POST /api/trash/purge`

#### Scenario: A list failed to load
- **WHEN** the trashed receipts list failed to load and 3 trashed transactions are listed
- **THEN** the "Empty trash" button is disabled

### Requirement: Recycle Bin loading and errors
While any trashed-record list loads, the page SHALL show a skeleton. If a list fails and no records are available, it SHALL show "Couldn't load the recycle bin" with a Retry button that refetches every list. If a list fails but other lists have records, it SHALL keep showing those records and SHALL show an alert, with a Retry button that refetches every list, saying that some deleted items couldn't load. When the failure was the trash changing mid-read, the alert SHALL say so.

#### Scenario: One list fails during refetch
- **WHEN** the transactions list fails to refetch while receipts are loaded
- **THEN** the page keeps showing the receipts
- **AND** it shows an alert with a Retry button

#### Scenario: Trash changed while loading
- **WHEN** the trashed receipts read fails because the trash changed between pages, and trashed transactions are loaded
- **THEN** the alert reads "The trash changed while it was loading. Reload to see the current list."

## ADDED Requirements

### Requirement: Recycle Bin reads a consistent trash
When the trashed `total` a list endpoint reports changes between the pages of one read, the Recycle Bin SHALL fail that read instead of combining two versions of the list.

#### Scenario: Trash changes mid-read
- **WHEN** a receipt is trashed while the Recycle Bin is reading the second page of trashed receipts
- **THEN** that read fails, and the page does not show a list that skips or repeats a receipt
