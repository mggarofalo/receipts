# portable-backup Specification

## Purpose

Portable backup lets an Admin export the whole business database as one self-contained SQLite file and restore such a file into an installation. It covers the `/api/backup/export` and `/api/backup/import` endpoints, the `/admin/backup` page, the `DbExporter` CLI and the offline backup inspection and normalization tool. It does not cover raw PostgreSQL dumps, schema migration or seeding (see `database-operations`). The meaning of the restored taxonomy, approvals, envelopes and canonical descriptions belongs to `category-taxonomy`, `approved-category-mappings`, `envelope-attribution` and `normalized-descriptions`.

## Requirements

### Requirement: Admin-only access
Both `POST /api/backup/export` and `POST /api/backup/import` SHALL require the Admin role, from a JWT or from an API key whose user is an Admin. An unauthenticated caller SHALL receive 401 and an authenticated non-Admin SHALL receive 403.

#### Scenario: Non-admin export
- **WHEN** a caller with only the User role posts to `/api/backup/export`
- **THEN** the server returns 403 and no file is produced

#### Scenario: Admin API key import
- **WHEN** an API key belonging to an Admin posts a valid backup to `/api/backup/import`
- **THEN** the import runs as for a signed-in Admin

### Requirement: Compressed export download
`POST /api/backup/export` SHALL return the portable SQLite file wrapped in gzip, as `application/octet-stream` with the filename `receipts-backup-{yyyyMMdd-HHmmss}.db.gz` in UTC. The SQLite file SHALL carry `backup_metadata` rows `export_version` = `15`, `exported_at` (ISO 8601) and `format` = `receipts-sqlite-backup`. Export SHALL never change the source data. If the export fails for any reason other than cancellation, the server SHALL return a bodiless 500.

#### Scenario: Successful export
- **WHEN** an Admin posts to `/api/backup/export` at 2026-12-06 14:03:09 UTC
- **THEN** the server returns 200 with a gzip stream named `receipts-backup-20261206-140309.db.gz`
- **AND** decompressing it gives a SQLite file whose `export_version` is `15`

#### Scenario: Export failure
- **WHEN** the export service throws while building the file
- **THEN** the server returns 500 with no body and leaves no temporary file behind

### Requirement: Export is a consistent snapshot
An export SHALL read every included table from one read-only snapshot of the database. Writes committed while the export runs SHALL NOT appear in that file, so no file mixes old parent rows with new child rows.

#### Scenario: Concurrent edit during export
- **WHEN** a receipt and its items are edited and committed after the export has started reading
- **THEN** the file holds the receipt and items as they were before the edit
- **AND** the next export holds the edited values

### Requirement: Backup includes business data and trash
An export SHALL include accounts, cards, categories, subcategories, item templates, receipts, receipt items, transactions, adjustments, YNAB settings and sync state, canonical descriptions, duplicate decisions, catalog evidence, taxonomy, classification and operation history, saved review decisions and envelope data. It SHALL include rows in trash with their deletion time, actor and cascade parent. It SHALL keep legacy image paths but no image files.

#### Scenario: Trashed receipt is exported
- **WHEN** an Admin exports while one receipt is in trash
- **THEN** the file contains that receipt and records its deletion time and actor

### Requirement: Backup excludes identity, logs and regenerable data
An export SHALL exclude Identity users and authentication settings, `AuditLogs`, `AuthAuditLogs`, `YnabSyncEvents`, `YnabServerKnowledge`, canonical-description embedding vectors, category assistance settings, connection, attempts and usage, pending name promotions, and the links a rejection detached.

#### Scenario: Users are not exported
- **WHEN** an Admin exports an installation with three users and two API keys
- **THEN** the file contains no users, passwords, roles or API keys

### Requirement: Upload checks before reading the file
`POST /api/backup/import` SHALL take one multipart field named `file`. A request body larger than 100 MB SHALL be refused without importing anything. The server SHALL return 400 with a `detail` when the file is missing or empty ("No file was uploaded."), or has an extension other than `.sqlite`, `.sqlite3`, `.db` or `.gz` (compared case-insensitively). These checks SHALL run before the import service is called.

#### Scenario: Wrong extension
- **WHEN** an Admin uploads `backup.zip`
- **THEN** the server returns 400 with `detail` "Invalid file extension '.zip'. Allowed: .sqlite, .sqlite3, .db, .gz"
- **AND** the database is not touched

#### Scenario: Oversized upload
- **WHEN** an Admin uploads a 150 MB `backup.db.gz`
- **THEN** the request is refused and the database is not touched

#### Scenario: Empty upload
- **WHEN** an Admin uploads a 0-byte `backup.db`
- **THEN** the server returns 400 with `detail` "No file was uploaded."

### Requirement: Gzip and raw SQLite are both accepted
The importer SHALL detect gzip by its first two bytes, not by the file name, and decompress it. A file without the gzip signature SHALL be read as raw SQLite. The restored SQLite file SHALL be at most 512 MiB after decompression. A broken gzip stream, a file that does not start with the SQLite header, or a file over the 512 MiB cap SHALL be rejected with 400 and a `detail` before any database change.

#### Scenario: Raw file of an older format
- **WHEN** an Admin uploads an uncompressed format 9 file named `old.db`
- **THEN** it is restored exactly as its gzip-compressed copy would be

#### Scenario: Not a SQLite file
- **WHEN** an Admin uploads a text file renamed `backup.db`
- **THEN** the server returns 400 with `detail` "The uploaded file is not a valid SQLite database."

#### Scenario: Decompression bomb
- **WHEN** an Admin uploads a 5 MB `.db.gz` that expands past 512 MiB
- **THEN** the server returns 400 with `detail` "SQLite file exceeds maximum allowed size of 512 MB." and nothing is written

### Requirement: Accepted format versions
The importer SHALL accept `export_version` 1 through 15. A file without `backup_metadata` or without an `export_version` row SHALL be read as version 1. A non-integer or out-of-range version SHALL be rejected with 400. From version 5 on, the file SHALL contain every table its version requires, and a missing table SHALL be rejected with 400 naming the table; a missing table never turns a restore into a partial one.

#### Scenario: Future format
- **WHEN** an Admin uploads a file whose `export_version` is `16`
- **THEN** the server returns 400 with `detail` "Unsupported backup export_version '16'. Supported versions are 1 through 15."

#### Scenario: Missing required table
- **WHEN** an Admin uploads a version 15 file without the `taxonomy_archive` table
- **THEN** the server returns 400 with `detail` "Backup export_version=15 is missing required 'taxonomy_archive' table."

### Requirement: Restore merges by ID and never deletes
Import SHALL upsert each business row by its ID: a row the destination lacks is created and an existing row is updated. A destination row that the file omits SHALL be kept. For format 10 and later, each restored row SHALL take the active or trash state recorded in the file. For formats 1 to 9, every imported row SHALL become active. The response SHALL report created and updated counts per entity, plus `totalCreated` and `totalUpdated`.

#### Scenario: Destination-only receipt survives
- **WHEN** the destination has receipt R1 and the uploaded file does not contain R1
- **THEN** after import R1 still exists unchanged

#### Scenario: Trash state restored
- **WHEN** a format 15 file records receipt R2 as in trash and the destination has R2 active
- **THEN** after import R2 is in trash with the file's deletion time and actor
- **AND** `receiptsUpdated` counts R2

### Requirement: Import response
A successful import SHALL return 200 with `Created` and `Updated` counts for accounts, cards, categories, subcategories, itemTemplates, receipts, receiptItems, transactions, adjustments, acceptedDuplicatePairs, envelopes, occasions, itemTypeEnvelopeDefaults and ynabEnvelopeMappings (for example `receiptsCreated`), plus `totalCreated` and `totalUpdated`. The totals SHALL also count YNAB budget, mapping and sync-record rows and canonical descriptions, which have no field of their own.

#### Scenario: Totals include unlisted rows
- **WHEN** an import creates 2 accounts and 3 canonical descriptions and nothing else
- **THEN** `accountsCreated` is 2 and `totalCreated` is 5

### Requirement: Import is all or nothing
An import SHALL run in one database transaction. Any failure SHALL roll back every change, including fences and history it had appended. A database constraint conflict SHALL return 400 with `detail` "Backup data conflicts with database constraints. The import was rolled back." A malformed value SHALL return 400 with a `detail` starting "The backup file contains invalid data:". Any other rule violation found while reading or validating the file SHALL return 400 with its reason in `detail`.

#### Scenario: Name collides with an unrelated row
- **WHEN** the file holds a category whose name collides with an unrelated active destination category
- **THEN** the server returns 400 with `detail` "Backup data conflicts with database constraints. The import was rolled back."
- **AND** no row from the file is written

#### Scenario: Unsupported currency
- **WHEN** a receipt item in the file uses a currency code the application does not support
- **THEN** the server returns 400 and the destination is unchanged

### Requirement: History admission for format 10 and later
For format 10 and later, the destination's taxonomy, classification, operation and legacy-migration history SHALL be empty or an exact prefix of the file's history. Otherwise import SHALL return 400 with a `detail` before any business row changes, for example "Restore would rewind taxonomy head." or "Restore would overwrite a later classification." Matching names SHALL NOT count as shared lineage.

#### Scenario: Restoring an older backup over newer history
- **WHEN** the destination has taxonomy revisions R1 to R5 and the file has only R1 to R4
- **THEN** the server returns 400 with `detail` "Restore would rewind taxonomy head."

### Requirement: Later-format evidence and replay
The same prefix rule SHALL apply to approved-category mapping chains (format 11+), historical operation evidence (format 12+) and saved review decisions (format 14+); a divergent destination row SHALL be rejected with 400. Rows identical to the file SHALL be accepted as a replay. Destination rows the file does not mention SHALL be kept.

#### Scenario: Same file twice
- **WHEN** an Admin imports the same format 15 file twice into one installation
- **THEN** both imports succeed and the second appends no new history

### Requirement: Clean restore into a pristine installation
For format 10 and later, when every business table in the destination holds exactly its migration seed rows and nothing else, import SHALL remove the seed category, subcategory and template suggestions before restoring the file, so the result holds only the file's business contents. A single extra, edited, missing or referenced row SHALL disable this cleanup, and ordinary upserts SHALL then apply. Formats 1 to 9 SHALL never trigger this cleanup.

#### Scenario: Fresh install
- **WHEN** an Admin imports a format 15 file into a freshly migrated database
- **THEN** the seed suggestion categories that the file does not contain are gone after import

#### Scenario: Edited seed
- **WHEN** one seed category was renamed before the import
- **THEN** no seed rows are removed and the file's rows are upserted alongside them

### Requirement: Fresh-target conversion for formats 1 to 9
A format 1 to 9 file SHALL be converted, in the same transaction, into an initial taxonomy and classifications built only from the file's category, subcategory and item evidence (see `category-taxonomy`). It SHALL require a destination at untouched empty genesis, with no receipt items (including trash) and at most the untouched seed suggestions. Otherwise it SHALL return 400 with a `detail` telling the Admin to restore into a fresh database.

#### Scenario: Old file into a populated installation
- **WHEN** an Admin imports a format 8 file into an installation that already has receipt items
- **THEN** the server returns 400 and no business row changes

### Requirement: Legacy file limits and exact replay
A format 1 to 9 file with more than 100,000 combined category, subcategory and item rows SHALL be rejected with 400. Re-importing the byte-identical file SHALL be a no-op that returns 200 with every count 0 and keeps later edits. A changed or repacked file SHALL count as a different file.

#### Scenario: Exact replay
- **WHEN** an Admin imports the same format 8 file a second time after editing some receipts
- **THEN** the server returns 200 with `totalCreated` 0 and `totalUpdated` 0
- **AND** the edits are kept

### Requirement: Envelopes from older formats
A format 15 file SHALL restore envelopes, occasions, item-type defaults, envelope-to-YNAB links and envelope choices. A format 14 or older file SHALL instead derive envelopes from its YNAB category mappings, as the envelope deploy backfill does (see `envelope-attribution`). That SHALL require a destination with no envelopes, archived or not, and no item-type defaults; otherwise import SHALL return 400 with a `detail` saying to restore into a fresh database.

#### Scenario: Format 14 into an installation with envelopes
- **WHEN** an Admin imports a format 14 file into an installation that has an envelope "Groceries"
- **THEN** the server returns 400 and nothing is written

### Requirement: References must resolve inside the file
From format 5 on, every canonical-description link, neighbour reference and accepted duplicate pair in the file SHALL point to rows included in the same file; destination rows SHALL NOT satisfy a missing reference. An accepted pair SHALL hold two distinct receipt IDs in canonical order, and a pair ID that already belongs to different receipts SHALL be rejected. Each violation SHALL return 400 with a `detail`.

#### Scenario: Dangling canonical link
- **WHEN** a receipt item in a format 10 file links to a canonical description the file does not contain
- **THEN** the server returns 400 with `detail` "Backup curation references a canonical description that is not included in the backup."

#### Scenario: Pair ID reused
- **WHEN** the file's accepted pair P1 joins receipts A and B, but the destination's P1 joins receipts C and D
- **THEN** the server returns 400 and nothing is written

### Requirement: Consolidation authority in the file
From format 9 on, reviewed consolidation records in the file SHALL retire the named canonical descriptions and move their purchase, template and mapping links to an included active survivor before the upserts run (see `normalized-descriptions`). An ordinary omission SHALL never retire a canonical description.

#### Scenario: Offline consolidation
- **WHEN** a normalized file retires canonical description X in favour of survivor Y
- **THEN** after import X is gone and the items that linked to X link to Y

### Requirement: One import at a time
Only one import SHALL run against a database at a time, across all API instances; a second import SHALL wait for the first to commit or roll back. An import cancelled while waiting SHALL write nothing. The in-place legacy taxonomy migration SHALL wait on the same lock.

#### Scenario: Two Admins import at once
- **WHEN** two Admins post imports to different API instances sharing one database
- **THEN** the second import starts only after the first has finished

### Requirement: Business writes wait during import
While a format 10 or later import holds its locks, writes to canonical descriptions, categories, subcategories, templates, receipts, items, transactions, adjustments, accepted pairs and YNAB sync records SHALL wait until it ends; reads SHALL continue. When a transaction, item or adjustment in the file moves to another receipt while the import starts, the server SHALL return 409 with `detail` "Receipt children changed parents while the backup import was starting. Retry the import."

#### Scenario: Concurrent receipt edit
- **WHEN** a user saves a receipt while a format 15 import is running
- **THEN** the save completes only after the import commits or rolls back

### Requirement: Restore fences assistants
Every import SHALL, inside its transaction, turn off category assistance consent, give the deployment a new restore generation and retire queued and in-flight assistance attempts, recording a settings audit entry with actor `backup_restore`. It SHALL also turn off ChatGPT normalization assistance, cancel pending ChatGPT runs and open review-inbox items with code `context_changed`, and move active catalog operations to `restored`. A rolled-back import SHALL leave all of these unchanged.

#### Scenario: Assistance after restore
- **WHEN** category assistance is enabled and an Admin imports a backup
- **THEN** assistance is disabled afterwards and must be re-enabled by its owner

#### Scenario: Pending catalog preview
- **WHEN** a catalog operation preview is active and an import commits
- **THEN** the operation is `restored` with error `context_changed` and a new preview is needed

#### Scenario: Failed import keeps assistance on
- **WHEN** category assistance is enabled and an import fails validation
- **THEN** assistance is still enabled

### Requirement: Restore cancels open classification operations
A format 10 or later import SHALL cancel approved-mapping and category-restructure operations in preview or applying. A background approved-mapping sweep started under an older restore generation SHALL never continue. While a restructure undo is in progress, import SHALL return 400 with `detail` "A category restructure is still being undone. Finish undoing it before restoring."

#### Scenario: Restructure being undone
- **WHEN** an Admin imports a format 15 file while a category restructure is being undone
- **THEN** the server returns 400 and nothing is written

#### Scenario: Restructure preview
- **WHEN** a restructure is in preview and a format 15 import commits
- **THEN** the restructure is cancelled

### Requirement: Embedding vectors rebuild after restore
Restored canonical descriptions SHALL have no embedding vectors unless the destination already held a vector for the same matching text. When the embedding service is configured, the background worker SHALL rebuild missing or outdated vectors for canonical rows before other sources. Restored canonical descriptions, their labels and their curation SHALL be readable as soon as the import commits, before any vector is rebuilt.

#### Scenario: Fresh restore
- **WHEN** an Admin restores a file with 200 canonical descriptions into a fresh database
- **THEN** the descriptions are listed immediately and their vectors appear as the worker rebuilds them

### Requirement: Other sessions refresh after a committed import
After the import service commits, the server SHALL send a realtime `backup-import` change to all sessions, even when every count is 0 or the request was cancelled after commit. Validation failures, failures or cancellation before commit, and exports SHALL NOT send it. On receiving it, a client SHALL refresh ledger, card, taxonomy, category, template, YNAB and envelope data, but not authentication, user, role or API-key data.

#### Scenario: Zero-count import
- **WHEN** an exact legacy replay returns all counts 0
- **THEN** other sessions still receive a `backup-import` change

#### Scenario: Rejected import
- **WHEN** an import is rejected with 400
- **THEN** no `backup-import` change is sent

### Requirement: Backup page access and export
The client SHALL serve the Backup & Restore page at `/admin/backup` behind the Admin route guard (see `app-shell`). Its Export Backup button SHALL show "Exporting..." while pending, download the file under the server's filename and then show "Backup exported successfully." The command palette SHALL offer Admins "Export Backup" and "Go to Backup & Restore".

#### Scenario: Export from the page
- **WHEN** an Admin clicks Export Backup and the server answers with `receipts-backup-20261206-140309.db.gz`
- **THEN** the browser saves `receipts-backup-20261206-140309.db.gz` and the page shows "Backup exported successfully."

#### Scenario: Palette for a non-Admin
- **WHEN** a user without the Admin role opens the command palette
- **THEN** neither "Export Backup" nor "Go to Backup & Restore" is offered

### Requirement: Backup page import
The page SHALL have a file picker accepting `.gz`, `.sqlite`, `.sqlite3` and `.db` that shows the file name and size, and an Import Backup button that opens a Confirm Import dialog. The dialog SHALL warn that existing records will be updated and new ones added, and SHALL not close while pending. Success SHALL toast "Import complete: {totalCreated} created, {totalUpdated} updated." and clear the file. Failure SHALL close the dialog, show an error and keep the file.

#### Scenario: Confirmed import
- **WHEN** an Admin picks `receipts-backup-20261206-140309.db.gz`, clicks Import Backup and then Confirm Import
- **THEN** the page uploads the file and shows "Import complete: 67 created, 9 updated."

#### Scenario: Rejected import
- **WHEN** the server answers the upload with 400
- **THEN** the page shows "Invalid or corrupt backup file." and the selected file remains

### Requirement: Transfer deadline and local refresh
Each browser export and import SHALL have one 5-minute deadline covering the request, any token refresh and replay, and reading the response. A failed transfer SHALL NOT navigate away and SHALL show one error. The client SHALL NOT retry an import automatically. After a successful import the current session SHALL refresh the same restored data as a `backup-import` change, even without a realtime connection.

#### Scenario: Slow import
- **WHEN** an import takes 4 minutes to return
- **THEN** the client waits and shows the result

#### Scenario: Timeout
- **WHEN** an import has not answered after 5 minutes
- **THEN** the client shows an error and does not resend the file

### Requirement: DbExporter CLI
`dotnet run --project src/Tools/DbExporter [-- <output-path>]` SHALL write an uncompressed portable SQLite export in the API's format. With a path it SHALL move the file there, replacing any existing file; without one it SHALL leave it in the temp directory and log the path. It SHALL exit 1 when no database is configured or the export fails, and 0 on success. There SHALL be no import CLI.

#### Scenario: Scheduled export
- **WHEN** cron runs `dotnet run --project src/Tools/DbExporter -- /backups/receipts.db` with `POSTGRES_*` set
- **THEN** `/backups/receipts.db` holds a raw SQLite backup and the process exits 0

#### Scenario: No database
- **WHEN** the tool runs with no `POSTGRES_*` variables or connection string
- **THEN** it prints the configuration error and exits 1

### Requirement: Offline tool inputs
The `tools/Receipts.BackupNormalizer` tool SHALL offer `inspect`, `propose`, `verify-baseline`, `validate-manifest`, `apply` and `verify` on raw SQLite backups of formats 6, 8, 9, 10, 11, 12, 13, 14 and 15. It SHALL never change the source. It SHALL reject a source with `-wal`, `-shm` or `-journal` sidecars, a source that changes during inspection, and a source that is itself a previous offline output.

#### Scenario: Chained normalization
- **WHEN** `apply` is given a previous output B as `--source`
- **THEN** the tool exits 1 and B is unchanged

#### Scenario: Unsupported format
- **WHEN** `inspect` is given a format 7 backup
- **THEN** the tool exits 1

### Requirement: Offline tool outputs
Output paths SHALL not already exist. `apply` SHALL keep the format of a format 10 or later source, write format 9 for older sources, and leave taxonomy, classification, migration and deletion evidence unchanged. The tool SHALL exit 0 on success, 2 on bad arguments with a usage line, and 1 on any other failure with a generic message that contains no backup data.

#### Scenario: Apply to an existing path
- **WHEN** `apply` is run with `--output B.db` and `B.db` already exists
- **THEN** the tool exits 1 and writes nothing
