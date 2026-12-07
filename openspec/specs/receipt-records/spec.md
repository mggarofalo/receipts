# receipt-records Specification

## Purpose

Defines how people and API clients create, read, list, edit and delete receipts and the records a receipt owns: items, transactions (payments) and adjustments. It covers field validation, money and unit-price precision, list filters and sort columns, the delete calls, and the Receipts list and Receipt detail pages. It does not cover how totals must reconcile (`receipt-balance`), the New Receipt form (`complete-receipt-entry`), what deletion does and how restore works (`trash`), trips (`occasions-and-trips`), item type (`purchase-classification`), envelopes (`envelope-attribution`), or the shared error, paging, audit and notification rules (`api-conventions`, `change-audit-log`, `realtime-updates`).

## Requirements

### Requirement: Any signed-in caller
Every route in this spec SHALL accept any authenticated caller, signed in with a JWT or an API key, with either the `User` or the `Admin` role. No route in this spec SHALL require the `Admin` role. A request without valid credentials SHALL receive 401.

#### Scenario: User role edits a receipt
- **WHEN** a caller with only the `User` role sends `PUT /api/receipts/{id}` with valid fields
- **THEN** the server returns 204 and the receipt is updated

#### Scenario: No credentials
- **WHEN** a request to `GET /api/receipts` carries no token and no API key
- **THEN** the server returns 401

### Requirement: Receipt fields
A receipt SHALL have a location, a date and a tax amount. The location SHALL be 1 to 200 characters and SHALL NOT be blank. The date SHALL be no later than today in the server's local time zone. The tax amount SHALL be a number with two-decimal money precision, and the server SHALL NOT check its sign. A failing field SHALL return 400 with "Location must not be empty." or "Date must be prior to the current date".

#### Scenario: Blank location
- **WHEN** a caller posts a receipt with location "   "
- **THEN** the server returns 400 with "Location must not be empty."

#### Scenario: Future date
- **WHEN** a caller posts a receipt dated tomorrow
- **THEN** the server returns 400 with "Date must be prior to the current date"

#### Scenario: Today is accepted
- **WHEN** a caller posts a receipt dated today
- **THEN** the server returns 200

#### Scenario: Location too long
- **WHEN** a caller posts a receipt whose location has 201 characters
- **THEN** the server returns 400

### Requirement: Create and update receipts
`POST /api/receipts` SHALL create one receipt and return 200 with it and its new `id`. `POST /api/receipts/batch` SHALL create each listed receipt and return 200 with them in request order. `PUT /api/receipts/{id}` SHALL replace location, date and tax amount and return 204; the route `id` SHALL win over a body `id`. `PUT /api/receipts/batch` SHALL return 204, or 404 and change nothing when any listed receipt is missing. A missing or trashed receipt SHALL return a bodiless 404.

#### Scenario: Create one receipt
- **WHEN** a caller posts `{ "location": "Costco", "date": "2026-03-01", "taxAmount": 1.25 }` to `/api/receipts`
- **THEN** the server returns 200 with those values and a new `id`

#### Scenario: Body id is ignored
- **WHEN** a caller sends `PUT /api/receipts/A` with a body whose `id` is B
- **THEN** receipt A is updated and receipt B is unchanged

#### Scenario: Batch with one missing receipt
- **WHEN** a caller sends `PUT /api/receipts/batch` for receipt A and a trashed receipt C
- **THEN** the server returns 404 and receipt A is unchanged

### Requirement: Receipt choices on create and update
Receipt create and update SHALL accept optional `paidFromEnvelopeId` and `occasionId`. On update, an omitted or null value SHALL keep the stored choice, and a new value SHALL be applied to the receipt's items as `envelope-attribution` and `occasions-and-trips` describe.

#### Scenario: Omitted choice is kept
- **WHEN** a receipt has occasion O and a caller sends `PUT /api/receipts/{id}` without `occasionId`
- **THEN** the receipt keeps occasion O

#### Scenario: New choice reaches the items
- **WHEN** a caller sends `PUT /api/receipts/{id}` with a new `occasionId`
- **THEN** the receipt and its items without their own occasion take the new occasion

### Requirement: Read one receipt
`GET /api/receipts/{id}` SHALL return 200 with `id`, `location`, `date`, `taxAmount`, `paidFromEnvelopeId` and `occasionId`. `GET /api/receipts-with-items?receiptId={id}` SHALL return the receipt with all its live items and live adjustments, plus the totals and warnings defined in `receipt-balance`. Both SHALL return a bodiless 404 for a receipt that is missing or in the trash.

#### Scenario: Trashed receipt is not found
- **WHEN** a caller requests `GET /api/receipts/{id}` for a receipt in the trash
- **THEN** the server returns 404 with no body

#### Scenario: Only live items
- **WHEN** a receipt has three live items and one trashed item
- **THEN** `GET /api/receipts-with-items?receiptId={id}` lists the three live items only

### Requirement: Receipt list order
`GET /api/receipts` SHALL return live receipts as `{ data, total, offset, limit }`, with `offset` 0 and `limit` 50 by default and a maximum limit of 500 (see `api-conventions`). `sortBy` SHALL be one of `location`, `date`, `taxAmount` or `expectedTotal`, ignoring case. Without `sortBy` the list SHALL sort by date, newest first. Ties SHALL break on receipt id, so pages never repeat or skip a row.

#### Scenario: Bad sort column
- **WHEN** a caller requests `GET /api/receipts?sortBy=total`
- **THEN** the server returns 400 with detail "Invalid sortBy 'total'. Allowed: location, date, taxAmount, expectedTotal"

#### Scenario: Sort by expected total
- **WHEN** a caller requests `GET /api/receipts?sortBy=expectedTotal&sortDirection=desc`
- **THEN** the receipt with the largest items plus tax plus adjustments comes first

### Requirement: Receipt list filters
`q` SHALL keep receipts whose location contains the trimmed text, ignoring case; a blank `q` means no filter. `location` SHALL keep receipts whose location equals the value byte for byte, without trimming or case folding. `cardId` SHALL keep receipts with a live transaction on that card, and `accountId` receipts with a live transaction on a card under that account. Filters SHALL combine with AND, and `total` SHALL count the filtered set.

#### Scenario: Case-insensitive search
- **WHEN** receipts exist at "Costco Wholesale" and "Target", and a caller requests `GET /api/receipts?q=%20costco%20`
- **THEN** only the Costco Wholesale receipt is returned

#### Scenario: Exact location drill-down
- **WHEN** receipts exist at "Walmart", "walmart" and "Walmart " (trailing space), and a caller requests `GET /api/receipts?location=Walmart`
- **THEN** only the receipt at "Walmart" is returned

#### Scenario: Filter by card
- **WHEN** a caller requests `GET /api/receipts?cardId={card}`
- **THEN** only receipts with a live transaction on that card are returned

### Requirement: Receipt list row summary
Each list row SHALL carry the totals and `balanceState` from `receipt-balance`, `itemCount`, and item review counts. `categorySummary` SHALL list distinct top-level item types of its items in ordinal order, at most three, then " +N". `paymentSummary` SHALL list distinct "Account · Card" labels of its transactions (the card name alone when the card has no account), in default string order, at most three, then " +N". Empty when nothing applies.

#### Scenario: More than three categories
- **WHEN** a receipt's items have top-level types Dairy, Bakery, Produce, Meat and Frozen
- **THEN** `categorySummary` is "Bakery, Dairy, Frozen +2"

#### Scenario: Unpaid receipt
- **WHEN** a receipt has no transactions
- **THEN** `paymentSummary` is empty

### Requirement: Location suggestions
`GET /api/receipts/locations` SHALL return `{ locations }`: the distinct locations of live receipts, most used first, then alphabetical. A non-blank `q` SHALL keep locations that start with `q`, ignoring case. `limit` SHALL default to 20 and SHALL be between 1 and 100.

#### Scenario: Prefix match by frequency
- **WHEN** there are 5 receipts at "Costco", 2 at "Cost Plus" and 9 at "Target", and a caller requests `GET /api/receipts/locations?q=cos`
- **THEN** the response is `["Costco", "Cost Plus"]`

#### Scenario: Limit out of range
- **WHEN** a caller requests `GET /api/receipts/locations?limit=101`
- **THEN** the server returns 400 with detail "limit must be between 1 and 100"

### Requirement: Item fields
An item SHALL have a non-blank `description`, a `quantity` above 0 and a `unitPrice` above 0. `receiptItemCode` SHALL be optional. The request fields `category` and `subcategory` SHALL be accepted and ignored; an item's type is set only through classification. A failing field SHALL return 400 with "Description must not be empty.", "Quantity must be positive." or "Unit price must be positive."

#### Scenario: Zero unit price
- **WHEN** a caller posts an item with unit price 0
- **THEN** the server returns 400 with "Unit price must be positive."

#### Scenario: Legacy category ignored
- **WHEN** a caller posts a new item with `category` "Food"
- **THEN** the item is saved and its stored `category` label is empty

### Requirement: Item precision
Quantity and unit price SHALL be stored with four decimal places. The server SHALL compute every new or edited line total from quantity and unit price by the rule in `receipt-balance`. A request SHALL NOT carry a line total, and the item response SHALL NOT include one.

#### Scenario: Sub-cent unit price kept
- **WHEN** a caller saves an item with quantity 2 and unit price 3.459
- **THEN** a later read returns unit price 3.459 and the receipt subtotal counts 6.92 for that line

### Requirement: Create items on a receipt
`POST /api/receipts/{receiptId}/receipt-items` SHALL create one item and return 200 with it. The `/batch` route SHALL create each listed item and return them in request order. A missing or trashed receipt SHALL return 404 with a `detail` and save nothing. `itemTemplateId`, `classification` and `normalizationIntent` follow `item-templates`, `purchase-classification` and `normalized-descriptions`; a rejected normalization choice SHALL return 400 or 403 and save nothing.

#### Scenario: Receipt in the trash
- **WHEN** a caller posts an item to a receipt that is in the trash
- **THEN** the server returns 404 with detail "Receipt {receiptId} not found."
- **AND** no item is saved

### Requirement: Children need an active receipt
Creating an item, transaction or adjustment SHALL return 409 with detail "The receipt is no longer active. Restore or reload it before adding or restoring its children." when the receipt is moved to the trash while the write is saving. Nothing SHALL be saved.

#### Scenario: Payment races a delete
- **WHEN** one user deletes a receipt while another posts a transaction to it
- **THEN** the transaction request returns 404 or 409, and no transaction is left on the trashed receipt

### Requirement: Replayable item writes
Item create and update SHALL accept an optional `clientRequestId` query parameter. For the same signed-in user, repeating a request with the same `clientRequestId` and the same body SHALL return the first result without saving again. Reusing it with a different body or a different kind of write SHALL return 409. Repeating a create whose items were since deleted SHALL return 409. An all-zero `clientRequestId` SHALL return 400.

#### Scenario: Retry after a lost response
- **WHEN** a caller repeats `POST /api/receipts/{receiptId}/receipt-items?clientRequestId=R` with the same body
- **THEN** the server returns 200 with the item saved the first time, and no second item exists

#### Scenario: Reused id with new facts
- **WHEN** a caller reuses `clientRequestId` R with a different description
- **THEN** the server returns 409 with detail "This request ID was already used for different receipt facts or normalization choices."

#### Scenario: Replay after delete
- **WHEN** the item created by request R was deleted and the caller repeats request R
- **THEN** the server returns 409 with detail "Items created by this request are no longer live. Restore them instead of repeating creation."

#### Scenario: Empty request id
- **WHEN** a caller sends `clientRequestId=00000000-0000-0000-0000-000000000000`
- **THEN** the server returns 400 with detail "Supply a nonempty client request ID."

### Requirement: Update items
`PUT /api/receipt-items/{id}` SHALL replace the item's code, description, quantity and unit price, recompute its line total and return 204. The route `id` SHALL win over a body `id`. A missing or trashed item SHALL return a bodiless 404. An edit SHALL NOT move the item to another receipt or change its stored legacy labels. `PUT /api/receipt-items/batch` SHALL return 204, or a bodiless 404 when the first listed item is missing.

#### Scenario: Edit quantity
- **WHEN** a caller changes an item from quantity 1 to quantity 3 at unit price 2.50
- **THEN** the server returns 204 and the item's line total becomes 7.50

#### Scenario: Missing item
- **WHEN** a caller sends `PUT /api/receipt-items/{id}` for an id that does not exist
- **THEN** the server returns 404 with no body

### Requirement: Item list filters
`GET /api/receipt-items` SHALL return live items with the shared paging rules. `sortBy` SHALL be `description`, `quantity`, `unitPrice` or `totalAmount`; the default is description ascending. `receiptId` SHALL return only that receipt's items and ignore other filters. Otherwise a non-blank `q` SHALL match the description or item code, ignoring case, or the name of the item's recorded type or an ancestor of it. `normalizedDescriptionId` SHALL keep items linked to that normalized description.

#### Scenario: Items of one receipt
- **WHEN** a caller requests `GET /api/receipt-items?receiptId={id}`
- **THEN** only that receipt's live items are returned, sorted by description

#### Scenario: Search by item code
- **WHEN** an item has code "1234567" and a caller requests `GET /api/receipt-items?q=4567`
- **THEN** that item is returned

#### Scenario: Empty normalized description id
- **WHEN** a caller requests `GET /api/receipt-items?normalizedDescriptionId=00000000-0000-0000-0000-000000000000`
- **THEN** the server returns 400 with detail "normalizedDescriptionId must not be an empty GUID"

### Requirement: Item code suggestions
`GET /api/receipt-items/suggestions?itemCode=...` SHALL return past item codes containing `itemCode`, grouped and matched ignoring case, ordered by use count, at most `limit` (default 10). Each SHALL carry the code, description and unit price of the latest item in the group, and that item's recorded top two type levels as `category` and `subcategory`. With `location`, matches there (ignoring case) SHALL come back alone as `matchType` `location`; if none, all locations are used as `global`.

#### Scenario: Location matches first
- **WHEN** code "4011" was used 3 times at "Costco" and 10 times at "Sam's Club", and a caller asks for "4011" at "costco"
- **THEN** one suggestion is returned with `matchType` `location`, built from a Costco item

#### Scenario: Fall back to all locations
- **WHEN** no item at "Target" has a code containing "4011"
- **THEN** the suggestions come from every location with `matchType` `global`

### Requirement: Transaction fields
A transaction SHALL have a non-zero `amount`, a `date` no later than today, and a non-empty `cardId`. A negative amount, such as a refund, SHALL be accepted. A failing field SHALL return 400 with "Amount must be non-zero.", "Date must be prior to the current date" or "Card ID must not be empty." The response `accountId` SHALL be the card's current parent account, read at request time and never stored.

#### Scenario: Zero amount
- **WHEN** a caller posts a transaction with amount 0
- **THEN** the server returns 400 with "Amount must be non-zero."

#### Scenario: Account follows the card
- **WHEN** a card moves from account A to account B
- **THEN** reading its earlier transactions returns `accountId` B

### Requirement: Create and update transactions
`POST /api/receipts/{receiptId}/transactions` and `/transactions/batch` SHALL create transactions and return 200 with them. `PUT /api/transactions/{id}` and `PUT /api/transactions/batch` SHALL update them and return 204; the route `id` SHALL win over a body `id`. Each write SHALL first pass the balance check in `receipt-balance`. A missing or trashed receipt on create SHALL return 404 with a `detail`; a missing transaction on update SHALL return a bodiless 404.

#### Scenario: Create on a missing receipt
- **WHEN** a caller posts a transaction to a receipt id that does not exist
- **THEN** the server returns 404 with detail "Receipt {receiptId} not found." and saves nothing

#### Scenario: Update a missing transaction
- **WHEN** a caller sends `PUT /api/transactions/{id}` for an unknown id
- **THEN** the server returns 404 with no body

### Requirement: Adjustment fields
An adjustment SHALL have a `type`, a non-zero signed `amount` and an optional `description`. The type SHALL be `tip`, `discount`, `rounding`, `loyaltyRedemption`, `coupon`, `storeCredit` or `other`, ignoring case. Type `other` SHALL need a non-blank description. Responses SHALL return the type as its enum name, such as `LoyaltyRedemption`. A failing field SHALL return 400, for example with "Type must not be empty." or "Amount must be non-zero."

#### Scenario: Unknown type
- **WHEN** a caller posts an adjustment with type "fee"
- **THEN** the server returns 400 with "Type must be a valid adjustment type."

#### Scenario: Other without description
- **WHEN** a caller posts an adjustment with type "other", amount -2.00 and no description
- **THEN** the server returns 400 with "Description is required when type is 'other'."

#### Scenario: Negative discount
- **WHEN** a caller posts `{ "type": "discount", "amount": -5.00 }`
- **THEN** the server returns 200 and the receipt's expected total drops by 5.00

### Requirement: Create and update adjustments
`POST /api/receipts/{receiptId}/adjustments` SHALL create one adjustment and return 200 with it; there is no batch create. A missing or trashed receipt SHALL return 404 with detail "Receipt {receiptId} not found." `PUT /api/adjustments/{id}` SHALL replace type, amount and description and return 204, or a bodiless 404 when the adjustment is missing. The route `id` SHALL win over a body `id`. Adjustment writes SHALL NOT run a balance check.

#### Scenario: Adjustment may unbalance a receipt
- **WHEN** a balanced receipt gets a new tip adjustment of 3.00
- **THEN** the server returns 200 even though the receipt is now out of balance

### Requirement: Transaction and adjustment lists
`GET /api/transactions` and `GET /api/adjustments` SHALL list live records with the shared paging rules and an optional `receiptId` filter. Transactions SHALL sort by `amount` or `date`, newest date first by default. Adjustments SHALL sort by `type`, `amount` or `description`, by type ascending by default.

#### Scenario: Payments of one receipt
- **WHEN** a caller requests `GET /api/transactions?receiptId={id}`
- **THEN** only that receipt's live transactions are returned, newest first

#### Scenario: Bad adjustment sort
- **WHEN** a caller requests `GET /api/adjustments?sortBy=date`
- **THEN** the server returns 400 with detail "Invalid sortBy 'date'. Allowed: type, amount, description"

### Requirement: Delete calls
`DELETE /api/receipts`, `DELETE /api/receipt-items`, `DELETE /api/transactions` and `DELETE /api/adjustments` SHALL take a JSON array of ids, move those records to the trash as `trash` describes, and return 204. Ids that match no live record SHALL be skipped without error. An empty array SHALL return 400 with "Request body must contain at least one item."

#### Scenario: Delete a receipt
- **WHEN** a caller sends `DELETE /api/receipts` with one receipt id
- **THEN** the server returns 204 and the receipt no longer appears in `GET /api/receipts`

#### Scenario: Unknown id
- **WHEN** a caller sends `DELETE /api/adjustments` with an id that does not exist
- **THEN** the server returns 204 and nothing changes

### Requirement: Receipts list page
The Receipts page at `/receipts` SHALL show the server list, newest first, with page controls above and below. Date, Merchant and Total SHALL sort on the server and return to page 1. Each row SHALL show date, merchant, expected total, payment summary or "Unpaid", item and review counts, a balance chip and a YNAB chip. The search box and the Date and Tax amount filters SHALL act on the loaded page only. Clicking a row, or Enter on it, SHALL expand a breakdown (see `receipt-balance`).

#### Scenario: Search covers the loaded page only
- **WHEN** a person types "costco" while page 1 of 3 is loaded
- **THEN** only matching rows from page 1 are shown

#### Scenario: Drill-down from a report
- **WHEN** the page opens with `?location=Target`
- **THEN** it lists only receipts at exactly "Target" and shows "Filtered to receipts at “Target”." with a "Clear filter" button

### Requirement: Receipts list actions and states
The Receipts page SHALL offer "Quick add" for a header-only receipt, "New receipt" linking to `/receipts/new`, Edit on each row, and Delete for selected rows after a confirmation that says they can be restored from the trash. With no receipts and no search or filter it SHALL show "No receipts yet". A failed first load SHALL show "Couldn't load receipts" with Retry, not an empty list.

#### Scenario: First run
- **WHEN** there are no receipts and no search or filter is active
- **THEN** the page shows "No receipts yet" with a "New receipt" link

#### Scenario: Load failure
- **WHEN** the first load of receipts fails
- **THEN** the page shows "Couldn't load receipts" with a Retry button

#### Scenario: Quick add validation
- **WHEN** a person submits Quick add with a future date or a negative tax amount
- **THEN** the form shows "Date cannot be in the future" or "Tax amount must be non-negative" and sends nothing

### Requirement: Receipt detail page
The page at `/receipts/{id}` SHALL show the receipt's location, date and "REC-" plus the first 8 characters of the id in upper case. It SHALL show cards for items, adjustments and transactions, each with Add, Edit and multi-select Delete, plus purchase review counts and the receipt's change history. An empty card SHALL say "No items for this receipt.", "No adjustments for this receipt." or "No transactions for this receipt." Edit on the header SHALL change location, date and tax amount.

#### Scenario: Receipt not found
- **WHEN** a person opens `/receipts/{id}` and the server returns 404
- **THEN** the page shows "Receipt not found" and "No receipt matches this ID. It may have been deleted." with "Back to receipts" and no Retry

#### Scenario: Other load failure
- **WHEN** loading the receipt fails with a 500
- **THEN** the page shows "Receipt unavailable" with a Retry button

### Requirement: Saving on the receipt detail page
On the detail page, a new transaction SHALL default to the receipt's date, and the item form SHALL need an item code. A failed save SHALL keep the dialog open, show each field error from the problem document next to its field, and show the server's message as an error toast. A successful save SHALL close the dialog and show a toast such as "Receipt item created" or "Transaction updated".

#### Scenario: Item form needs a code
- **WHEN** a person adds an item on the detail page without an item code
- **THEN** the form shows "Item code is required" and sends nothing

#### Scenario: Server rejects an item
- **WHEN** a person saves an item with unit price 0 and the server returns 400
- **THEN** the dialog stays open and shows "Unit price must be positive."
