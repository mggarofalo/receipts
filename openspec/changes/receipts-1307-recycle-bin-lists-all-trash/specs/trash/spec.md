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

## ADDED Requirements

### Requirement: Recycle Bin reads a consistent trash
When the trashed `total` a list endpoint reports changes between the pages of one read, the Recycle Bin SHALL fail that read instead of combining two versions of the list.

#### Scenario: Trash changes mid-read
- **WHEN** a receipt is trashed while the Recycle Bin is reading the second page of trashed receipts
- **THEN** that read fails, and the page does not show a list that skips or repeats a receipt
