# occasions-and-trips Specification

## Purpose

Defines occasions and the trip read model. An occasion is an optional tag for a purchase, such as an event, a holiday or a gift. It is never required at entry, and a person can put it on a receipt or on single items. A trip is not a stored thing: it is a read-only view of one receipt with its items, its transactions and their accounts, and soft warnings. Envelopes and how an item's envelope is recorded belong to `envelope-attribution`. Reporting filters by occasion belong to `category-reporting`, and occasions created by restructure plans belong to `category-restructure`. Receipts, items and transactions themselves belong to `receipt-records`, warning rules to `receipt-balance`, and emptying the trash to `trash`. This spec owns the `GET /api/trips` response shape.

## Requirements

### Requirement: Occasion records
An occasion SHALL have an `id`, a `name` and an `isActive` flag. `isActive` false SHALL mean archived: the occasion stays on past purchases but cannot be newly chosen. Every `/api/occasions` route SHALL require an authenticated caller and no role.

#### Scenario: Read an archived occasion
- **WHEN** a caller sends `GET /api/occasions/{id}` for an archived occasion
- **THEN** the server returns 200 with `isActive` false

### Requirement: List and read occasions
`GET /api/occasions` SHALL return `{ data }` with every live occasion, ordered by name, without paging. `isActive=true` or `isActive=false` SHALL return only active or only archived occasions. Occasions in the trash SHALL never be listed. `GET /api/occasions/{id}` SHALL return one occasion with 200, or a bodiless 404 when it does not exist or is in the trash.

#### Scenario: Active only
- **WHEN** occasions "Birthday" (active) and "Easter" (archived) exist and a caller sends `GET /api/occasions?isActive=true`
- **THEN** only "Birthday" is returned

#### Scenario: Missing occasion
- **WHEN** a caller reads an occasion id that does not exist
- **THEN** the server returns 404 with no body

### Requirement: Create an occasion
`POST /api/occasions` SHALL create an occasion and return it with 201 and a `Location` of `/api/occasions/{id}`. `name` SHALL be required, 1 to 200 characters and not only whitespace. A blank name SHALL return 400 with error "Name must not be blank.". The name SHALL be stored with outer whitespace trimmed. `isActive` SHALL default to true.

#### Scenario: Trimmed name
- **WHEN** a caller posts an occasion named "  Easter  "
- **THEN** the server returns 201 and the occasion is named "Easter"

#### Scenario: Blank name
- **WHEN** a caller posts an occasion named "   "
- **THEN** the server returns 400 with error "Name must not be blank." and nothing is created

### Requirement: Occasion names are unique among live occasions
No two live occasions SHALL share a trimmed name; the comparison SHALL be exact, so case differences count as different names. Creating or renaming to a taken name SHALL return 409 with `detail` "An occasion named '{name}' already exists." and change nothing. An archived occasion SHALL still hold its name. An occasion in the trash SHALL NOT.

#### Scenario: Duplicate create
- **WHEN** occasion "Easter" exists and a caller creates "Easter"
- **THEN** the server returns 409 with `detail` "An occasion named 'Easter' already exists."

#### Scenario: Archived name is still taken
- **WHEN** archived occasion "Easter" exists and a caller creates "Easter"
- **THEN** the server returns 409

### Requirement: Rename or archive an occasion
`PUT /api/occasions/{id}` SHALL set the occasion's `name` and `isActive` from the body and return 204. Both fields SHALL be required, with the same name rules as create. Setting `isActive` false SHALL archive the occasion. Purchases that carry it SHALL keep it. Setting `isActive` true SHALL restore it as a choice. A missing occasion SHALL return a bodiless 404.

#### Scenario: Archive
- **WHEN** a caller sets "Easter" to `isActive` false while 4 items carry it
- **THEN** the server returns 204 and the 4 items still carry "Easter"

#### Scenario: Rename to a taken name
- **WHEN** a caller renames "Birthday" to "Easter" while "Easter" exists
- **THEN** the server returns 409 and "Birthday" is unchanged

### Requirement: Delete only an unused occasion
`DELETE /api/occasions/{id}` SHALL move an occasion that no receipt or item references, trashed ones included, to the trash and return 204. Otherwise it SHALL return 409 with `detail` "Cannot delete — the occasion is used by {items} item(s) and {receipts} receipt(s). Archive it instead." and `itemCount` and `receiptCount` extensions. A missing occasion SHALL return a bodiless 404. Emptying the trash SHALL remove a trashed, unreferenced occasion for good (see `trash`).

#### Scenario: Used occasion
- **WHEN** a caller deletes an occasion that 3 items and 1 receipt carry
- **THEN** the server returns 409 with `itemCount` 3 and `receiptCount` 1

#### Scenario: Unused occasion
- **WHEN** a caller deletes an occasion nothing carries
- **THEN** the server returns 204, the occasion leaves every list, and its name can be used again

### Requirement: Only active occasions can be newly chosen
A write that gives a receipt or an item an occasion it did not already have SHALL need that occasion to exist, be live and be active. Otherwise the write SHALL fail with 400 and `detail` "Occasion must exist and be active.", and nothing SHALL change. Keeping an occasion the record already carries SHALL be allowed even after it is archived. This SHALL apply to creating a receipt, creating items, editing a receipt or item, and the budget-choice routes.

#### Scenario: Choose an archived occasion
- **WHEN** a person saves a new receipt with archived occasion "Easter"
- **THEN** the server returns 400 with `detail` "Occasion must exist and be active." and saves nothing

#### Scenario: Keep an archived occasion
- **WHEN** a person edits the location of a receipt that carries archived occasion "Easter"
- **THEN** the edit succeeds and the receipt still carries "Easter"

### Requirement: Receipt occasion flows to its items
A receipt's occasion SHALL be a convenience for its items. A new item with no occasion of its own SHALL take its receipt's occasion, when that occasion is still active. When the receipt's occasion changes, items that carried the previous occasion, or none when there was none, SHALL take the new one, including items in the trash. Items with a different occasion SHALL keep it.

#### Scenario: Change the receipt occasion
- **WHEN** a receipt with occasion "Birthday" has items A ("Birthday") and B ("Graduation"), and its occasion is changed to "Party"
- **THEN** item A carries "Party" and item B still carries "Graduation"

#### Scenario: New item on an archived receipt occasion
- **WHEN** an item is added to a receipt whose occasion "Easter" has been archived
- **THEN** the new item has no occasion

### Requirement: Setting and clearing occasions
`PUT /api/receipts/{id}/budget-choices` and `PUT /api/receipt-items/{id}/budget-choices` SHALL replace the occasion along with the envelope choice and return 204. A null `occasionId` SHALL clear the tag. A missing receipt or item SHALL return 404. An ordinary edit of a receipt or item that sends no occasion SHALL keep the stored one, so it can never clear it.

#### Scenario: Clear an item's occasion
- **WHEN** a caller sends `PUT /api/receipt-items/{id}/budget-choices` with `occasionId` null
- **THEN** the server returns 204 and the item has no occasion

#### Scenario: Ordinary edit without an occasion
- **WHEN** a caller updates a receipt's date with no `occasionId` in the body
- **THEN** the receipt keeps its occasion

### Requirement: Occasions in settings
The Envelopes settings page (`/settings/envelopes`) SHALL have an Occasions section described as "Optional tags such as an event or a holiday. Never required at entry.". It SHALL let a person add an occasion by name, rename one, Archive or Restore one, and delete one after a confirmation. An archived occasion SHALL show an "Archived" badge. A refused delete or duplicate name SHALL show the server's `detail` in a toast.

#### Scenario: Archive from settings
- **WHEN** a person presses Archive on "Easter"
- **THEN** "Easter" shows the "Archived" badge and its button reads Restore

### Requirement: Occasion chip on receipts
The new-receipt page and the receipt's items card SHALL show an occasion chip. It SHALL read "Occasion" until one is chosen and then show the chosen name, with a "Remove occasion" button. Its menu SHALL list active occasions plus the receipt's current one; any archived entry SHALL be disabled. The chip SHALL be hidden when no occasion is chosen and none is active. On a saved receipt, a choice SHALL be saved at once through the receipt budget-choice route.

#### Scenario: No occasions defined
- **WHEN** no active occasion exists and the receipt has none
- **THEN** no occasion chip is shown

#### Scenario: Remove from a saved receipt
- **WHEN** a person presses "Remove occasion" on a saved receipt
- **THEN** the receipt's occasion is cleared on the server and the chip reads "Occasion"

### Requirement: Trip is a read-only view of a receipt
`GET /api/trips?receiptId={id}` SHALL return 200 with `receipt` (the receipt with its items), `transactions` (each live transaction with its account) and `warnings`. It SHALL write nothing, and trips SHALL have no other route. A receipt that does not exist or is in the trash SHALL return a bodiless 404. A receipt with no transactions SHALL return an empty `transactions` list.

#### Scenario: Receipt with two transactions
- **WHEN** a caller requests the trip for a receipt with 3 items and 2 transactions on different accounts
- **THEN** the response has the receipt with 3 items and 2 transactions, each with its account

#### Scenario: Missing receipt
- **WHEN** a caller requests the trip for a receipt id that does not exist
- **THEN** the server returns 404 with no body

### Requirement: Trip warnings
A trip's `warnings` SHALL be a list in which each entry has `property`, `message` and `severity`, with severity 0 for Info and 1 for Warning. It SHALL hold the receipt's own warnings and the warnings about its transactions. Which warnings exist and when they fire SHALL be defined by `receipt-balance`. Warnings SHALL NOT block anything, and a trip with none SHALL return an empty list.

#### Scenario: Early transaction
- **WHEN** a receipt dated 2026-03-10 has a transaction dated 2026-03-08
- **THEN** the trip's `warnings` include an entry with `property` "Transaction.Date" and `severity` 1

#### Scenario: No warnings
- **WHEN** a receipt has nothing to warn about
- **THEN** the trip returns `warnings` as an empty list
