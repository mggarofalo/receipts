# duplicate-detection Specification

## Purpose

Defines the duplicate-receipt report: how candidate double entries are grouped by date, location and payment total, how a user accepts a group as genuinely separate purchases, what later edit invalidates that acceptance, and the Duplicate Detection report in the client. Any authenticated user can use it. Deleting a receipt from the report uses the delete call owned by `receipt-records`, and trash behaviour is owned by `trash`. The other reports on the reports hub belong to `spending-reports`.

## Requirements

### Requirement: Report parameters
`GET /api/reports/duplicates` SHALL accept `matchOn` (`dateAndLocation`, `dateAndTotal` or `dateAndLocationAndTotal`; default `dateAndLocation`), `locationTolerance` (`exact` or `normalized`; default `exact`), `totalTolerance` (a number of at least 0; default 0) and `includeAccepted` (default false). `matchOn` and `locationTolerance` SHALL be matched ignoring case. Any authenticated caller SHALL be allowed.

#### Scenario: Defaults
- **WHEN** a user calls `GET /api/reports/duplicates` with no parameters
- **THEN** the server groups by date and exact location and omits accepted groups

#### Scenario: Case ignored
- **WHEN** a user calls the report with `matchOn=DATEANDTOTAL`
- **THEN** the server returns 200 and groups by date and total

### Requirement: Report parameter validation
An unknown `matchOn` SHALL return 400 with `detail` "Invalid matchOn '<value>'. Allowed: dateAndLocation, dateAndTotal, dateAndLocationAndTotal". An unknown `locationTolerance` SHALL return 400 with `detail` "Invalid locationTolerance '<value>'. Allowed: exact, normalized". A negative `totalTolerance` SHALL return 400 with `detail` "totalTolerance must be >= 0".

#### Scenario: Unknown mode
- **WHEN** a user calls `GET /api/reports/duplicates?matchOn=amount`
- **THEN** the server returns 400 with `detail` naming "amount" and the three allowed values

#### Scenario: Negative tolerance
- **WHEN** a user calls `GET /api/reports/duplicates?totalTolerance=-1`
- **THEN** the server returns 400 with `detail` "totalTolerance must be >= 0"

### Requirement: Candidate receipts
The report SHALL consider every live receipt. A receipt's total SHALL be the sum of its live transactions, or 0 when it has none. Trashed receipts and trashed transactions SHALL NOT count.

#### Scenario: Trashed receipt ignored
- **WHEN** two receipts share a date and location and one of them is in the trash
- **THEN** the report shows no group for them

### Requirement: Date and location grouping
With `matchOn=dateAndLocation`, receipts with the same date and location SHALL form one group, whatever their totals. With `exact`, locations SHALL match exactly, case included. With `normalized`, locations SHALL be compared after trimming, lowercasing and collapsing runs of whitespace to one space. Only groups of at least 2 receipts SHALL be reported.

#### Scenario: Exact misses a spacing difference
- **WHEN** two receipts on 2025-01-01 have locations " Store  A " and "store a"
- **THEN** `exact` reports no group, and `normalized` reports one group of 2

#### Scenario: Totals ignored
- **WHEN** two receipts at "Costco" on 2025-03-02 total $10.00 and $250.00
- **THEN** they form one group with `matchKey` "2025-03-02 @ Costco"

### Requirement: Date and location match key
In `dateAndLocation` mode the `matchKey` SHALL read "<yyyy-MM-dd> @ <location>". It SHALL use the location of the group's first receipt after sorting by date, then location in ordinal (byte) order, then id.

#### Scenario: Normalized group key
- **WHEN** receipts on 2025-01-01 at "store a" and "Store A" form a normalized group
- **THEN** the `matchKey` is "2025-01-01 @ Store A", because "S" sorts before "s"

### Requirement: Total-based grouping
With `matchOn=dateAndTotal`, receipts SHALL be split by date. With `dateAndLocationAndTotal`, they SHALL be split by date and location, using the chosen location tolerance. Within a split, receipts SHALL be sorted by total, then receipt id. Each group SHALL start at the lowest remaining total and take every following receipt whose total is within `totalTolerance` of that first total, boundary included. Matching SHALL NOT chain from one receipt to the next.

#### Scenario: No chaining
- **WHEN** three receipts on one date total 10, 11 and 12 and `totalTolerance` is 1
- **THEN** the report has one group holding the receipts totalling 10 and 11

#### Scenario: Same result in any order
- **WHEN** the same three receipts are stored in a different order
- **THEN** the report still groups 10 with 11

### Requirement: Total-based match key
In total-based modes the `matchKey` SHALL read "<yyyy-MM-dd> — $<total>" for `dateAndTotal` and "<yyyy-MM-dd> @ <location> — $<total>" for `dateAndLocationAndTotal`. It SHALL use the first receipt's total to 2 decimals. It is a display label and SHALL NOT identify a group.

#### Scenario: Date and total key
- **WHEN** receipts on 2025-03-02 totalling 42.10 and 42.10 form a group
- **THEN** its `matchKey` is "2025-03-02 — $42.10"

### Requirement: Report counts
The response SHALL hold `groups`, `groupCount` and `totalDuplicateReceipts`. Each group SHALL hold `matchKey`, `receipts` and `isAccepted`. Each receipt SHALL hold `receiptId`, `location`, `date` and `transactionTotal`. `groupCount` and `totalDuplicateReceipts` SHALL count only the groups returned.

#### Scenario: Counts
- **WHEN** the report returns one group of 2 and one group of 3
- **THEN** `groupCount` is 2 and `totalDuplicateReceipts` is 5

### Requirement: Accepted groups are hidden
A group SHALL count as accepted only when every pair of its receipts has an active acceptance. Accepted groups SHALL be left out unless `includeAccepted=true`, which SHALL return them with `isAccepted` true. The check SHALL use receipt identities, so changing the mode or tolerances SHALL NOT undo an acceptance. A group that gains a receipt never reviewed with the others SHALL be reported again.

#### Scenario: Group gains a member
- **WHEN** receipts A and B were accepted, and a new receipt C joins their date-and-location group
- **THEN** the group A, B, C is reported with `isAccepted` false

#### Scenario: Partly accepted
- **WHEN** pairs A–B and B–C are accepted but A–C is not
- **THEN** the group A, B, C is reported

#### Scenario: Show accepted
- **WHEN** a user calls the report with `includeAccepted=true` and A, B are fully accepted
- **THEN** the group A, B is returned with `isAccepted` true

### Requirement: Accept a group as not duplicates
`POST /api/reports/duplicates/accepted` with `receiptIds` SHALL record every unordered pair of the distinct ids as "not a duplicate". It SHALL return 200 with `acceptedPairCount`, the number of pairs newly recorded. Pairs already accepted SHALL NOT be recorded again. A success SHALL publish a duplicate-acceptance change notification.

#### Scenario: Accept three receipts
- **WHEN** a user accepts receipts A, B and C, none accepted before
- **THEN** the server returns 200 with `acceptedPairCount` 3

#### Scenario: Accept again
- **WHEN** the user accepts A, B and C a second time
- **THEN** the server returns 200 with `acceptedPairCount` 0

### Requirement: Accept request validation
An accept request SHALL hold at least 2 distinct ids, at most 100 ids and no empty id. A violation SHALL return 400 with a validation problem whose `errors` hold "At least 2 distinct receipt IDs are required.", "Cannot accept more than 100 receipts at once." or "Each receipt ID must not be empty.".

#### Scenario: One receipt twice
- **WHEN** a user posts `receiptIds` [A, A]
- **THEN** the server returns 400 and `errors` holds "At least 2 distinct receipt IDs are required."

#### Scenario: Too many
- **WHEN** a user posts 101 receipt ids
- **THEN** the server returns 400 and `errors` holds "Cannot accept more than 100 receipts at once."

### Requirement: Accept needs live receipts
If any submitted receipt does not exist or is in the trash, the accept SHALL return 404 with `detail` "Receipt(s) not found: <ids>", listing at most 10 ids and adding " (+<n> more)" for the rest. No pair SHALL be recorded.

#### Scenario: Trashed member
- **WHEN** a user accepts A and B while B is in the trash
- **THEN** the server returns 404 with a `detail` naming B, and no pair is recorded

### Requirement: Undo an acceptance
`POST /api/reports/duplicates/accepted/remove` with `receiptIds` SHALL remove the active acceptances between every pair of the distinct ids, and only those pairs. It SHALL return 200 with `removedPairCount`, which is 0 when none existed. The request SHALL hold at least 2 distinct ids and no empty id, with no upper limit; a violation SHALL return 400 with a validation problem. A success SHALL publish a duplicate-acceptance change notification.

#### Scenario: Undo one cluster only
- **WHEN** A, B, C and D are all accepted together, and a user removes [A, B]
- **THEN** only the pair A–B is removed, and the other 5 pairs stay accepted

#### Scenario: Large group
- **WHEN** a user removes a group of 102 receipts
- **THEN** the server accepts the request and removes their pairs

#### Scenario: Accept again after undo
- **WHEN** a user undoes A–B and later accepts A and B again
- **THEN** the pair is recorded anew and `acceptedPairCount` is 1

### Requirement: Accepted groups are connected sets
`GET /api/reports/duplicates/accepted` SHALL return `groupCount` and `groups`. A group SHALL be a set of receipts connected through active accepted pairs, even if not every pair inside it is accepted. Groups SHALL be sorted newest `acceptedAt` first, where `acceptedAt` is the time of the group's newest pair. A group with fewer than 2 live members SHALL be left out.

#### Scenario: Chain of acceptances
- **WHEN** A–B and B–C are accepted separately
- **THEN** one group lists A, B and C

### Requirement: Accepted group contents
Each accepted group SHALL hold `memberReceiptIds` with every member, trashed receipts included. It SHALL hold `receipts` with only the live members, sorted by date, location and id.

#### Scenario: Trashed member still listed for undo
- **WHEN** A, B and C were accepted and C is in the trash
- **THEN** the group shows A and B in `receipts`, and A, B and C in `memberReceiptIds`

### Requirement: Fact changes invalidate an acceptance
An acceptance covers a receipt's date, exact location text and payment total. A saved change to any of these SHALL remove every active acceptance that includes the receipt, in the same transaction as the change. Adding, deleting or changing the amount of a payment SHALL count as a total change. Moving a payment to another receipt SHALL invalidate the acceptances of both receipts.

#### Scenario: Location edit
- **WHEN** receipt A in accepted pair A–B has its location changed
- **THEN** the pair A–B is no longer accepted and the group can be reported again

#### Scenario: Payment deleted
- **WHEN** a payment of receipt A is deleted
- **THEN** the pair A–B is no longer accepted

### Requirement: Changes that keep an acceptance
Changes to tax, items, payment dates or account, a no-op save and a net-zero change to the total SHALL NOT invalidate an acceptance. Changing a fact back SHALL NOT bring a removed acceptance back. A rejected or rolled-back write SHALL NOT invalidate anything.

#### Scenario: Tax edit
- **WHEN** receipt A's tax amount changes
- **THEN** the pair A–B stays accepted

#### Scenario: Revert
- **WHEN** A's date is changed and then changed back
- **THEN** the pair A–B stays un-accepted until the user accepts it again

### Requirement: Acceptances across the trash
Soft-deleting or restoring a receipt SHALL NOT invalidate its acceptances. While a receipt is in the trash, its total SHALL include the payments its delete trashed. Editing such a payment SHALL invalidate the receipt's acceptances. Editing a payment deleted on its own SHALL NOT. Permanently deleting a receipt SHALL remove its acceptances.

#### Scenario: Trash and restore
- **WHEN** receipt A in accepted pair A–B is deleted and then restored
- **THEN** the pair A–B is still accepted and the group stays hidden

### Requirement: Payment moved during a write is refused
When a concurrent write moves a payment to another receipt between the moment a payment write reads it and the moment it saves, the slower write SHALL fail with 409 and `detail` "A payment moved to another receipt. Reload it before saving." It SHALL save nothing and remove no acceptance.

#### Scenario: Concurrent move
- **WHEN** two requests race and one moves payment P to receipt B while the other is saving an edit to P under receipt A
- **THEN** the edit returns 409 with that `detail`, and the acceptances of A stay as they were

### Requirement: Acceptances are not audited
Accepting, undoing and invalidating an acceptance SHALL NOT write entries to the audit log. A removed acceptance SHALL be kept as a tombstone with the removing user or API key. The tombstone SHALL last until an Empty Trash that keeps neither of its receipts.

#### Scenario: Accept is not in the audit log
- **WHEN** a user accepts receipts A and B
- **THEN** the audit log has no entry for the acceptance

#### Scenario: Tombstone kept with a retained receipt
- **WHEN** pair A–B was undone and an Empty Trash keeps receipt A for its classification history
- **THEN** the undone A–B record is not purged

### Requirement: Health summary count
The `duplicateGroupCount` of `GET /api/reports/health-summary` SHALL count live date-and-exact-location groups of at least 2 receipts that are not fully accepted. The reports hub SHALL show it as "<n> duplicate group(s)" when above 0 and "All clear" when 0.

#### Scenario: Accepting clears the badge
- **WHEN** the only date-and-location group is accepted
- **THEN** `duplicateGroupCount` is 0 and the hub shows "All clear"

### Requirement: Report controls in the client
The Duplicate Detection report SHALL offer Match On, Location Matching, Total Tolerance and a "Show accepted groups" switch. Total Tolerance SHALL offer "Exact ($0.00)", "$0.01", "$0.05", "$0.10", "$0.50" and "$1.00". Location Matching SHALL show only for modes that compare locations, and Total Tolerance only for modes that compare totals. The settings SHALL be kept in the URL. `includeAccepted` SHALL be sent only while the switch is on.

#### Scenario: Date and total mode
- **WHEN** a user picks "Date & Total"
- **THEN** Total Tolerance is shown and Location Matching is hidden

### Requirement: Groups in the client
The client SHALL show the group and receipt counts, an "Export CSV" button, and a card per group with its `matchKey` and "<n> receipts in this group". Each receipt SHALL show location, date and total, with "Location differs" or "Total differs" when it differs from another receipt in the group. With no groups it SHALL show "No Duplicates Found". If the report fails it SHALL show "Failed to load duplicate detection report." and still show the accepted groups.

#### Scenario: Differences flagged
- **WHEN** a date-and-location group holds totals $10.00 and $12.00
- **THEN** both receipts show "Total differs"

#### Scenario: Report fails
- **WHEN** the report request fails and one accepted group exists
- **THEN** the client shows the failure message and the Accepted Groups section with its Undo button

### Requirement: Receipt actions in the report
Each receipt in a group SHALL have View, which opens `/receipts/{id}`, and Delete, which asks for confirmation and then deletes the receipt.

#### Scenario: View a receipt
- **WHEN** a user clicks View on a receipt in a group
- **THEN** the client opens that receipt's page

### Requirement: Accept and report again in the client
An unaccepted group SHALL have a "Not duplicates" button that accepts its receipts and shows "Marked as not duplicates — this group won't be reported again". An accepted group shown by the switch SHALL have an "Accepted" badge and a "Report again" button. That button SHALL remove the pairs among the displayed receipts and show "Acceptance undone — this group will be reported again". Only the group whose request is running SHALL have its button disabled.

#### Scenario: Mark not duplicates
- **WHEN** a user clicks "Not duplicates" on a group of 2
- **THEN** the client posts both receipt ids and the group disappears from the report

### Requirement: Accepted Groups section in the client
An "Accepted Groups" section SHALL list each accepted group with its live receipts and accept date, and an Undo button. Undo SHALL submit the group's `memberReceiptIds`. With no accepted groups the section SHALL show "No groups have been accepted yet.", and on failure "Failed to load accepted groups."

#### Scenario: Undo includes trashed members
- **WHEN** a user clicks Undo on an accepted group whose member C is in the trash
- **THEN** the client sends every member id, C included
