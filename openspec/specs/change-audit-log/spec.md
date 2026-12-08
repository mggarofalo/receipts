# change-audit-log Specification

## Purpose

Defines the change audit log: the record the server keeps of every saved change to business records such as receipts, transactions and accounts, with a field-by-field diff and who made it. It covers what is recorded and what is not, the Admin-only read routes `/api/audit` and `/api/audit/recent`, the client's Audit page at `/audit`, and the change history shown on a receipt. Sign-in and account events are in `security-audit-log`. Category taxonomy changes keep their own revision history, described in `category-taxonomy`.

## Requirements

### Requirement: Every saved change is recorded
When a business record is created, updated, deleted or restored, the server SHALL write a change entry for it. Each entry SHALL carry `id`, `entityType`, `entityId`, `action`, `changesJson`, `changedByUserId`, `changedByApiKeyId`, `changedAt` and `ipAddress`. `entityType` SHALL be the record type's name, such as `Receipt`, `ReceiptItem` or `Account`. `action` SHALL be `Create`, `Update`, `Delete`, `Restore`, `Merge` or `Split`. A rolled-back change SHALL leave no entry.

#### Scenario: Edit a receipt
- **WHEN** a user changes a receipt's location from "Costco" to "Costco Wholesale" and saves
- **THEN** an `Update` entry is written for that `Receipt` id in the same transaction

#### Scenario: Failed save
- **WHEN** a save fails partway and is rolled back
- **THEN** no change entry for it remains

### Requirement: Field-by-field diff
`changesJson` SHALL be a JSON array of field changes, each with `FieldName`, `OldValue` and `NewValue` as text or null. A `Create` entry SHALL list every field with a null `OldValue`. An `Update` entry SHALL list only the fields whose value changed, and a save that changes no value SHALL write no entry. Dates SHALL use ISO 8601 round-trip form, booleans "True" or "False", and other non-text values JSON. A hard `Delete` entry SHALL have an empty list.

#### Scenario: Only changed fields
- **WHEN** a user changes a receipt's location from "Costco" to "Target" and leaves its date alone
- **THEN** the `Update` entry lists only the location, with `OldValue` "Costco" and `NewValue` "Target"

#### Scenario: Save with no real change
- **WHEN** a user saves a receipt without changing any value
- **THEN** no entry is written

#### Scenario: New record
- **WHEN** a user creates an account
- **THEN** a `Create` entry lists each of its fields with `OldValue` null, and `entityId` is the new account's id

### Requirement: Soft delete and restore
Moving a record to the trash SHALL be recorded as `Delete`, and bringing it back SHALL be recorded as `Restore`. Each SHALL list the fields that changed, including the deletion timestamp.

#### Scenario: Trash a receipt
- **WHEN** a user deletes a receipt and it moves to the trash
- **THEN** a `Delete` entry is written for the receipt

#### Scenario: Restore it
- **WHEN** an Admin restores that receipt from the trash
- **THEN** a `Restore` entry is written for the receipt

### Requirement: Operation entries
Some operations SHALL write an entry that describes the operation as well as, or instead of, plain field diffs. An account merge SHALL write a `Merge` entry for each source account and one for the target. Merging or splitting normalized descriptions SHALL write `Merge` or `Split` entries. An operation that spans every record of a type, such as promoting pending names, SHALL write an entry with an empty `entityId` and an `operation` field that names it.

#### Scenario: Merge two accounts
- **WHEN** an Admin merges account A into account B
- **THEN** a `Merge` entry for A shows `mergedIntoAccountId` B, and a `Merge` entry for B shows `mergedFromAccountIds` A

#### Scenario: Bulk operation
- **WHEN** an Admin promotes all pending names
- **THEN** an `Update` entry with `entityType` `NormalizedDescription`, an empty `entityId` and `operation` "PromotePendingNames" is written

### Requirement: Who made the change
Each entry SHALL record the id of the signed-in user who made the change in `changedByUserId`, the API key used in `changedByApiKeyId`, and the request's IP address in `ipAddress`. A change made outside any request, such as by a background job, SHALL leave all three null.

#### Scenario: Change through an API key
- **WHEN** a script updates a card using an API key
- **THEN** the entry carries the key's id in `changedByApiKeyId`

#### Scenario: Background change
- **WHEN** a background job links a receipt item to a normalized description
- **THEN** the entry has no user, no API key and no IP address

### Requirement: What is not recorded
The server SHALL NOT write change entries for the change log itself, the security log, API keys, role memberships, category taxonomy and category assistance records, YNAB sync bookkeeping, accepted duplicate pairs, derived lookup tables, normalization work queues or seed history. Sample-data seeding and embedding generation SHALL write no change entries.

#### Scenario: API key use
- **WHEN** an API key's last-used time is updated on a request
- **THEN** no change entry is written

#### Scenario: Role change
- **WHEN** an Admin adds the Admin role to a user
- **THEN** no change entry is written for the role membership

### Requirement: User account changes
Changes to user accounts SHALL be recorded as entries with `entityType` `ApplicationUser` that list only `Id`, `UserName`, `Email`, `EmailConfirmed`, `PhoneNumber`, `PhoneNumberConfirmed`, `TwoFactorEnabled`, `LockoutEnabled`, `LockoutEnd`, `FirstName`, `LastName`, `MustResetPassword`, `CreatedAt` and the `Roles` field below. No other account column SHALL appear in any entry. A save that changes none of these fields SHALL write no entry.

#### Scenario: Admin edits a name
- **WHEN** an Admin changes a user's first name
- **THEN** an `ApplicationUser` `Update` entry is written for that user's id, listing `FirstName`

#### Scenario: Sign-in
- **WHEN** a user signs in
- **THEN** no `ApplicationUser` entry is written

#### Scenario: Password change
- **WHEN** a user changes their password
- **THEN** no change entry names `PasswordHash`, `SecurityStamp`, `ConcurrencyStamp`, `RefreshToken`, `RefreshSessionId`, `RefreshTokenExpiresAt`, `AccessFailedCount` or `LastLoginAt`

#### Scenario: New user
- **WHEN** an Admin creates a user with a password
- **THEN** the `ApplicationUser` `Create` entry lists only the listed fields

#### Scenario: Role added
- **WHEN** an Admin adds the Admin role to a user
- **THEN** no entry for that user lists `SecurityStamp` or `ConcurrencyStamp`, and the membership is recorded as described in "Role membership changes"

### Requirement: Change entries are kept
The server SHALL keep change entries indefinitely. No route or background job SHALL delete them.

#### Scenario: Old entry
- **WHEN** an entry is two years old
- **THEN** it can still be read through `/api/audit/recent`

### Requirement: Admin-only reading
Both `/api/audit` and `/api/audit/recent` SHALL require the Admin role. A signed-in caller without it SHALL receive 403 with no body, and a caller with no credentials SHALL receive 401.

#### Scenario: Ordinary user
- **WHEN** a user with only the "User" role sends `GET /api/audit/recent`
- **THEN** the server returns 403 with no body

### Requirement: Look up history by record, user or API key
`GET /api/audit` SHALL return the entries for one subject. When both `entityType` and `entityId` are given it SHALL return that record's entries. Otherwise, when `userId` is given, it SHALL return the entries made by that user. Otherwise, when `apiKeyId` is given, it SHALL return the entries made with that key. Matching SHALL be exact. With none of these, it SHALL return 400 with `detail` "At least one filter parameter (entityType+entityId, userId, or apiKeyId) is required."

#### Scenario: A receipt's history
- **WHEN** an Admin sends `GET /api/audit?entityType=Receipt&entityId=7f3c…`
- **THEN** the server returns 200 with that receipt's entries, newest first

#### Scenario: Record wins over user
- **WHEN** an Admin sends `entityType`, `entityId` and `userId` together
- **THEN** the server returns the record's entries and ignores `userId`

#### Scenario: Entity type alone
- **WHEN** an Admin sends `GET /api/audit?entityType=Receipt` with no other filter
- **THEN** the server returns 400 with the "At least one filter parameter" `detail`

### Requirement: Browse recent changes
`GET /api/audit/recent` SHALL return entries across all records, filtered by any of these optional parameters. `entityType` SHALL match exactly. `action` SHALL match an action name, ignoring case; an unknown action SHALL apply no action filter. `search` SHALL keep entries whose `entityId` contains the text. `dateFrom` SHALL keep entries at or after that instant. `dateTo` SHALL keep entries before the start of the next calendar day of the given value, read in the value's own UTC offset.

#### Scenario: Filter by action
- **WHEN** an Admin sends `GET /api/audit/recent?action=delete`
- **THEN** only `Delete` entries are returned

#### Scenario: Unknown action
- **WHEN** an Admin sends `GET /api/audit/recent?action=Archived`
- **THEN** entries of every action are returned

#### Scenario: Whole end day
- **WHEN** an Admin sends `dateTo=2026-12-05T00:00:00Z`
- **THEN** an entry at 2026-12-05T23:30:00Z is included and one at 2026-12-06T00:00:00Z is not

#### Scenario: Partial id
- **WHEN** an Admin sends `search=7f3c`
- **THEN** only entries whose `entityId` contains "7f3c" are returned

### Requirement: Paging and sorting the change log
Both change log routes SHALL return `data`, `total`, `offset` and `limit`, with `offset` 0 and `limit` 50 by default. `sortBy` SHALL accept `changedAt`, `entityType`, `action` and `entityId`, ignoring case, and `sortDirection` `asc` or `desc`. Without `sortBy` the newest entries SHALL come first. A negative offset, a limit outside 1 to 500, or an unknown `sortBy` or `sortDirection` SHALL return 400 with a `detail`.

#### Scenario: Negative offset
- **WHEN** an Admin sends `GET /api/audit/recent?offset=-5`
- **THEN** the server returns 400 with `detail` "offset must be non-negative"

#### Scenario: Limit of zero
- **WHEN** an Admin sends `GET /api/audit/recent?limit=0`
- **THEN** the server returns 400 with `detail` "limit must be between 1 and 500"

#### Scenario: Sort by entity type
- **WHEN** an Admin sends `GET /api/audit/recent?sortBy=entityType&sortDirection=asc`
- **THEN** entries come back ordered by entity type, A to Z

### Requirement: Audit page
The client SHALL offer an Admin-only Audit page at `/audit`, titled "Audit log". It SHALL list recent changes with a search box for entity ids, an entity type filter, an action filter, and From and To date pickers. The search SHALL wait 300 ms after typing stops. Changing any filter SHALL return to the first page. The table SHALL page on the server with 25 rows per page by default and SHALL sort newest first by default.

#### Scenario: Filter by type
- **WHEN** an Admin picks "Receipt Item" in the entity type filter
- **THEN** the client requests `/api/audit/recent` with `entityType=ReceiptItem` and `offset=0`

#### Scenario: Dates out of order
- **WHEN** an Admin has picked a From date
- **THEN** the To picker does not allow an earlier day

### Requirement: Audit table
The audit table SHALL show Timestamp, Entity Type, Entity ID, Action, Changed By and Changes; the first four SHALL be sortable. Entity types SHALL show labels, such as "Receipt Item". Entity ids SHALL be cut to 8 characters with the full id in a tooltip, and an empty id SHALL read "All". Changes SHALL show the number of field changes, which expands the row to show each diff. With no entries the table SHALL show "No audit log entries found.".

#### Scenario: Expand a change
- **WHEN** an Admin clicks the "3" in a row's Changes cell
- **THEN** the row expands to show three field diffs

#### Scenario: Bulk entry
- **WHEN** an entry has an empty `entityId`
- **THEN** its Entity ID cell reads "All"

### Requirement: Who changed it, in the table
The Changed By column SHALL show the user's email when the client knows it, otherwise the user id cut to 8 characters. A change made with only an API key SHALL read "API:" and the shortened key id. A change with neither SHALL read "System".

#### Scenario: Known user
- **WHEN** an entry was made by jane@example.com
- **THEN** its Changed By cell reads "jane@example.com"

#### Scenario: System change
- **WHEN** an entry has no user and no API key
- **THEN** its Changed By cell reads "System"

### Requirement: Field diff display
Each field diff SHALL show the field name in title case, such as "Unit Price" for `UnitPrice`. A field with no old value SHALL show the new value highlighted as added. A field with no new value SHALL show the old value struck through as removed. A field with both SHALL show a character-level diff with removed text struck through and added text highlighted. An empty value SHALL show as "(empty)".

#### Scenario: Changed text
- **WHEN** a field changed from "Costco" to "Costco Wholesale"
- **THEN** the diff shows "Costco" unchanged and " Wholesale" highlighted as added

#### Scenario: Empty new value on create
- **WHEN** a `Create` entry has a field whose new value is ""
- **THEN** the diff shows "(empty)" as the added value

### Requirement: Export the visible page
The Audit page SHALL offer Export CSV, which downloads the entries on the current page as `audit-log-YYYY-MM-DD.csv`. The file SHALL have the columns Timestamp, Entity Type, Entity ID, Action, Changed By (User), Changed By (API Key), IP Address and Changes JSON. A value with a comma, quote or line break SHALL be quoted, with quotes doubled. The button SHALL be disabled when the page has no entries.

#### Scenario: Export
- **WHEN** an Admin on page 2 of the Audit page clicks Export CSV
- **THEN** a CSV of the 25 entries on page 2 downloads

#### Scenario: Nothing to export
- **WHEN** the current filters match no entries
- **THEN** Export CSV is disabled

### Requirement: Receipt change history
The receipt detail page SHALL show a "Change history" card with up to 50 of that receipt's entries, newest first. Each entry SHALL show its action, a relative time (a date after 30 days) with the exact time in a tooltip, and any user id, API key id and IP address. Field changes SHALL be offered as "N field change(s)", which expands to the diffs. The list SHALL scroll after 400 pixels. With no entries, or a failed request, it SHALL show "No history available for this entity.".

#### Scenario: Receipt with history
- **WHEN** an Admin opens a receipt that was created and then edited twice
- **THEN** the card lists three entries, newest first

#### Scenario: Ordinary user
- **WHEN** a user with only the "User" role opens a receipt
- **THEN** the history request is refused with 403 and the card shows "No history available for this entity."

### Requirement: Audit page date range follows the local day
The Audit page SHALL send the To date as the chosen calendar date at midnight with the browser's UTC offset at the end of that day, so the range includes the whole chosen day in the browser's time zone. It SHALL send the From date as the instant the chosen day starts in that time zone.

#### Scenario: West of UTC
- **WHEN** an Admin in America/New_York picks To = 2026-12-05
- **THEN** the client sends `dateTo=2026-12-05T00:00:00-05:00`, and a change at 8 pm local that day (01:00Z on 12-06) is listed

#### Scenario: East of UTC
- **WHEN** an Admin in Australia/Sydney picks To = 2026-12-05
- **THEN** the client sends `dateTo=2026-12-05T00:00:00+11:00`, and a change at 11 pm local that day is listed

### Requirement: Role membership changes
A change to a user's roles SHALL write an `ApplicationUser` `Update` entry for that user with a `Roles` field. Its `OldValue` and `NewValue` SHALL be the roles before and after, sorted and joined with ", ". The entry SHALL be written in the same transaction as the membership change.

#### Scenario: Admin role granted
- **WHEN** an Admin adds the Admin role to a user who has the User role
- **THEN** an `ApplicationUser` `Update` entry for that user lists `Roles` with `OldValue` "User" and `NewValue` "Admin, User"
