# complete-receipt-entry Specification

## Purpose

Defines entering a whole receipt in one step: the `POST /api/receipts/complete` call that saves a receipt with its transactions, items and adjustments atomically, its retry and conflict rules, and the New Receipt page at `/receipts/new` that builds that request. It covers the header, payment and line-item sections, entry suggestions, the balance bar, submit and discard. Editing a saved receipt and the item code lookup belong to `receipt-records`, the arithmetic rules to `receipt-balance`, item types to `purchase-classification`, envelopes to `envelope-attribution`, product choices to `normalized-descriptions`, and template data to `item-templates`.

## Requirements

### Requirement: Atomic complete-receipt write
`POST /api/receipts/complete` SHALL accept a `receipt` header, a `transactions` array, an `items` array and an optional `adjustments` array (omitted means empty). On any failure, no receipt, transaction, item, adjustment, item type or audit entry from the request SHALL be observable. Success SHALL return 200 with `receipt`, `transactions`, `items` and `adjustments`, each with its new server ID.

#### Scenario: Full receipt saved
- **WHEN** a user posts a receipt at "Costco" dated 2024-01-01 with tax 0, one item of 2 x 3.50 and one transaction of 7.00
- **THEN** the server returns 200 with one receipt, one transaction and one item, all with new IDs
- **AND** the item's `receiptId` and the transaction's `receiptId` equal the new receipt's ID

#### Scenario: A late failure saves nothing
- **WHEN** a part of the write fails after the receipt row was prepared
- **THEN** no receipt, transaction, item, adjustment, item type, audit entry or retry record from the request is observable

### Requirement: Who may enter a receipt
The route SHALL accept any authenticated caller, with either a bearer token or an API key, in role Admin or User. An unauthenticated request SHALL return 401.

#### Scenario: Not signed in
- **WHEN** a request to `/api/receipts/complete` has no credentials
- **THEN** the server returns 401 and stores nothing

#### Scenario: Ordinary user
- **WHEN** a user with role User posts a valid complete receipt
- **THEN** the server returns 200

### Requirement: Header and payment validation
The server SHALL reject an invalid header or transaction with 400 and a validation problem document whose `errors` are keyed by field and whose `detail` joins the messages. The location SHALL NOT be empty ("Location must not be empty."). The receipt date and every transaction date SHALL NOT be after the server's local today. Each transaction amount SHALL NOT be zero, and its card ID SHALL NOT be the empty GUID.

#### Scenario: Future date
- **WHEN** a user posts a receipt dated tomorrow
- **THEN** the server returns 400 with "Date must be prior to the current date" and stores nothing

#### Scenario: Zero payment
- **WHEN** a transaction has amount 0
- **THEN** the server returns 400 with "Amount must be non-zero."

### Requirement: Item and adjustment validation
The server SHALL return 400 with a validation problem document when an item has an empty description, or a quantity or unit price that is not greater than 0. It SHALL also return 400 when an adjustment type is not one of `tip`, `discount`, `rounding`, `loyaltyRedemption`, `coupon`, `storeCredit` or `other` (compared without case), when an adjustment amount is zero, or when an `other` adjustment has no description.

#### Scenario: Zero unit price
- **WHEN** an item has unit price 0
- **THEN** the server returns 400 with "Unit price must be positive."

#### Scenario: Unknown adjustment type
- **WHEN** an adjustment has type "gratuity"
- **THEN** the server returns 400 with "Type must be a valid adjustment type."

#### Scenario: Other without a reason
- **WHEN** an adjustment has type "Other" and no description
- **THEN** the server returns 400 with "Description is required when type is 'other'."

### Requirement: Payments must balance the receipt
When the request has at least one transaction, the server SHALL compare the expected total with the transaction total, using the server write tolerance in `receipt-balance` ("Balance tolerances"). A gap beyond it SHALL return 400 with "Balance equation violated: expected total (<expected>) does not equal transaction total (<paid>)" under `Transactions`. With no transactions the server SHALL skip the check, and it SHALL accept an empty `items` array.

#### Scenario: Within a cent
- **WHEN** items and tax come to 10.00 and the single transaction is 9.99
- **THEN** the server saves the receipt

#### Scenario: Adjustment left out of payment
- **WHEN** items total 20.00, a tip adjustment is +3.00, and the transaction is 20.00
- **THEN** the server returns 400 with the balance message and stores nothing

#### Scenario: No transactions
- **WHEN** a request has one item of 5.00 and an empty `transactions` array
- **THEN** the server saves the receipt without a balance check

### Requirement: Server-owned item facts
The server SHALL compute each item's total from its quantity and unit price. It SHALL accept and ignore the retired `category` and `subcategory` labels and store none. It SHALL accept and ignore `itemTemplateId` on this route. A transaction SHALL store only its card; the response `accountId` SHALL be the card's current parent account.

#### Scenario: Legacy labels ignored
- **WHEN** an item is posted with `category` "Groceries" and no `classification`
- **THEN** the saved item stores no category label, and its item type follows `purchase-classification`

#### Scenario: Account derived from card
- **WHEN** a transaction names card C, which belongs to account A
- **THEN** the response transaction has `cardId` C and `accountId` A

### Requirement: Retry with a client request ID
A request MAY carry `clientRequestId`, scoped to the signed-in user. Repeating a key with the same receipt facts and choices SHALL return 200 with the receipt it already created, with the same receipt and item IDs, and SHALL create nothing new. Reusing a key with different facts or choices SHALL return 409 with `code` `receipt_request_conflict` and store nothing.

#### Scenario: Network retry
- **WHEN** a user posts a complete receipt with key K, the response is lost, and the client posts the same body again
- **THEN** the second response is 200 with the same receipt ID and item IDs, and only one receipt exists

#### Scenario: Same key, changed facts
- **WHEN** a user reuses key K after changing an item's quantity from 2 to 3
- **THEN** the server returns 409 with `code` `receipt_request_conflict` and stores nothing

### Requirement: Retry key refusals
The server SHALL return 409 with `code` `receipt_request_deleted` when the receipt a key created is now deleted. It SHALL return 400 with `code` `invalid_request_id` when the key is the empty GUID. It SHALL return 403 with `code` `request_actor_required` when no signed-in user can own the key.

#### Scenario: Replay after delete
- **WHEN** the receipt created with key K has been moved to the trash and the same request is posted again
- **THEN** the server returns 409 with `code` `receipt_request_deleted` and a `detail` that says to restore it

#### Scenario: Empty key
- **WHEN** a request carries `clientRequestId` 00000000-0000-0000-0000-000000000000 and no item type choice
- **THEN** the server returns 400 with `code` `invalid_request_id`

### Requirement: Item types chosen at entry
An item MAY carry an explicit `classification`, whose rules are in `purchase-classification`. A request in which any item carries `classification` SHALL include a non-empty `clientRequestId`, or the server SHALL return 400 with a `detail`. A classification refusal, including the classification write switch being off, SHALL return its 4xx and store no part of the receipt.

#### Scenario: Choice without a key
- **WHEN** an item carries a `classification` and the request has no `clientRequestId`
- **THEN** the server returns 400 with "Explicit aggregate classification requires a nonempty clientRequestId for atomic retries."

#### Scenario: Writes switched off
- **WHEN** an item carries a `classification` and classification writes are disabled
- **THEN** the server returns 409 and no receipt, item or retry record is stored

### Requirement: Envelope and occasion choices at entry
The receipt's `paidFromEnvelopeId` and `occasionId`, and each item's `envelopeId` and `occasionId`, SHALL each be omitted, null, or the ID of an active record. Otherwise the server SHALL return 400 with "Envelope must exist and be active." or "Occasion must exist and be active." and store nothing. Envelope derivation belongs to `envelope-attribution`.

#### Scenario: Archived envelope
- **WHEN** an item's `envelopeId` names an archived envelope
- **THEN** the server returns 400 with "Envelope must exist and be active."

### Requirement: Notification after commit
After a successful save the server SHALL publish one "created" change for the receipt, as defined in `realtime-updates`. A rejected request SHALL publish nothing.

#### Scenario: Other tab refreshes
- **WHEN** a user saves a complete receipt while another tab shows the receipt list
- **THEN** that tab receives a receipt-created change for the new receipt ID

### Requirement: New Receipt page header
The page at `/receipts/new` SHALL show the heading "New Receipt" and a header with Location, Date, Tax Amount and an occasion chip. Location SHALL be required, at most 200 characters, and SHALL offer the user's recent locations first, then server locations, while accepting a new value. Date SHALL be required and not in the future. Tax Amount SHALL default to 0 and SHALL NOT be negative.

#### Scenario: Location suggestions fail
- **WHEN** the server locations request fails
- **THEN** the page shows "Location suggestions unavailable. You can enter a location manually." with a retry control, and typing a location still works

#### Scenario: Negative tax
- **WHEN** the user enters tax -1.00 and submits
- **THEN** the Tax Amount field shows "Tax amount must be non-negative" and no request is sent

#### Scenario: Location change clears product choices
- **WHEN** a line has a chosen product and the user changes the location
- **THEN** that line's product choice is cleared

### Requirement: Adding payments
The Transactions section SHALL add a payment from an account, a card of that account, a non-zero amount and a date. The date SHALL default to the receipt date, and SHALL follow a later receipt date change while it is empty or still equal to the old receipt date. Add, or Ctrl+Enter or Cmd+Enter, SHALL append the payment, clear the draft and focus the card field. Each row SHALL show card, account, amount, date and Remove, and the header SHALL show the running total.

#### Scenario: Split payment
- **WHEN** the user adds 30.00 on one card and then 12.50 on another
- **THEN** both rows are listed and the section shows "Total: $42.50"

#### Scenario: Remove a payment
- **WHEN** the user clicks Remove on the 12.50 row
- **THEN** only the 30.00 row remains and the total shows "Total: $30.00"

### Requirement: Payment draft validation
Payment draft errors SHALL appear only after an Add attempt. When focus leaves the Transactions section the errors SHALL clear and the typed values SHALL stay. A card that is not in the chosen account SHALL be refused with an error on the card field.

#### Scenario: Zero amount
- **WHEN** the user clicks Add with amount 0
- **THEN** the amount field shows "Amount is required" and no row is added

#### Scenario: Leaving the section
- **WHEN** an Add attempt showed errors and the user tabs into Line Items
- **THEN** the errors disappear and the draft values remain

### Requirement: Adding line items
The Line Items section SHALL add an item from an optional item code, a required description (trimmed), a quantity above 0 (default 1), a unit price above 0 with up to four decimals, and an optional category. Add Item SHALL append the line, reset the draft and focus Item Code. Each row SHALL show description, quantity, unit price, line total, category path ("Unclassified" for an empty choice) and envelope chip. The header SHALL show the subtotal.

#### Scenario: Four-decimal price
- **WHEN** the user adds quantity 3 at unit price 0.3333
- **THEN** the row keeps unit price 0.3333 and shows line total $1.00

#### Scenario: Free line refused at submit
- **WHEN** the user enters a line at unit price 0 and clicks Add Item
- **THEN** the field shows "Unit price must be positive." and no row is added, so no save can fail on it

#### Scenario: Whitespace description
- **WHEN** the user enters "   " as the description and clicks Add Item
- **THEN** the field shows "Description is required" and no row is added

### Requirement: Editing and removing line items
Each line SHALL offer Edit and Remove. Edit SHALL let the user change description, quantity, unit price and category in place. Enter or the check button SHALL save the change, and the cross button SHALL cancel it. A change with an empty description or a unit price of 0 SHALL NOT save.

#### Scenario: Edit quantity
- **WHEN** the user edits a line from quantity 1 to 2 and presses Enter
- **THEN** the line shows quantity 2 and its line total doubles

#### Scenario: Empty edit
- **WHEN** the user clears the description in edit mode and clicks the check button
- **THEN** the line stays in edit mode and keeps its saved values

### Requirement: Item code suggestions in entry
Typing at least one character in Item Code SHALL query `GET /api/receipt-items/suggestions` (defined in `receipt-records`, "Item code suggestions") with the header location and limit 10, 300 ms after typing stops. Each row SHALL show code, description, item type, unit price and a "Location" or "Global" badge. Choosing a row SHALL fill item code, description and unit price. It SHALL fill the category with the row's item type only when the category is empty or Unclassified.

#### Scenario: Location badge
- **WHEN** the lookup returns a row with `matchType` `location`
- **THEN** the row shows a "Location" badge

#### Scenario: Category already chosen
- **WHEN** the user has chosen "Bakery" and then picks a code whose item type is "Dairy"
- **THEN** the category stays "Bakery"

#### Scenario: Empty category filled
- **WHEN** no category is chosen and the user picks a code whose item type is "Dairy"
- **THEN** the category becomes "Dairy"

### Requirement: Description suggestions in entry
Typing at least two characters in Description SHALL query `GET /api/item-templates/similar` with limit 5 and threshold 0.3 (see `item-templates`), 300 ms after typing stops. The list, headed "Matching descriptions", SHALL show product suggestions first (see `normalized-descriptions`), then other descriptions, at most 5 rows in all. Each description SHALL carry a "Template" or "History" badge. Choosing one SHALL replace only the description text.

#### Scenario: Description only
- **WHEN** the user picks the "Gallon of Milk" template row
- **THEN** the description becomes "Gallon of Milk" and the item code, quantity and unit price are unchanged

#### Scenario: Nothing similar
- **WHEN** the text is "zzqx" and the server returns no rows
- **THEN** the list shows "No similar items found"

#### Scenario: Lookup fails
- **WHEN** the similar-item request fails
- **THEN** the page shows "Description suggestions unavailable. You can enter the item manually." with a retry control

### Requirement: Suggestions follow the current text
A suggestion list SHALL hide results for older text while the newest text is still waiting for its query. Arrow Down and Arrow Up SHALL move the highlight, Enter SHALL choose the highlighted row instead of adding the item, and Escape SHALL close the list. The highlight SHALL return to the first row when the results change.

#### Scenario: Enter picks
- **WHEN** the description list is open with two rows and the user presses Arrow Down then Enter
- **THEN** the second row is applied and no item is added

#### Scenario: Text still settling
- **WHEN** results for "mil" are showing and the user types "k"
- **THEN** the "mil" results are hidden until the "milk" results arrive

### Requirement: Adjustments section
The Adjustments section SHALL say "Tips are positive; coupons and credits are negative." and SHALL show its signed total. Add adjustment SHALL open a dialog for type, amount and description, and each row SHALL offer edit and remove.

#### Scenario: Coupon
- **WHEN** the user adds a coupon of -2.00
- **THEN** the section shows "Total: -$2.00" and the receipt total drops by 2.00

### Requirement: Balance bar
A sticky bar SHALL show "Receipt total" (subtotal plus tax plus adjustments) and a badge. The badge SHALL read "Balanced" when the gap is within the New Receipt tolerance in `receipt-balance` ("Balance tolerances"), "Over by <amount>" when the receipt total is higher, and otherwise "Remaining: <amount>". Balance details SHALL list Subtotal, Tax, Adjustments, Expected Total and Transaction Total. Submit Receipt SHALL be disabled unless the badge reads "Balanced".

#### Scenario: Payments short
- **WHEN** items total 25.00 and transactions total 20.00
- **THEN** the badge shows "Over by $5.00" and Submit Receipt is disabled

#### Scenario: Balanced
- **WHEN** items total 25.00 and transactions total 25.00
- **THEN** the badge shows "Balanced" and Submit Receipt is enabled

### Requirement: Checks before saving
Submit SHALL check the header first; an invalid header SHALL focus the first invalid field and announce "Please fix the highlighted fields before submitting." The page SHALL require at least one transaction ("Add at least one transaction.") and at least one item ("Add at least one line item."), although the server does not.

#### Scenario: No items
- **WHEN** the user has a header and one payment but no line items and submits
- **THEN** the page shows "Add at least one line item." and sends no request

### Requirement: Item types re-checked before saving
Before posting, Submit SHALL re-pin each chosen category to the current category tree. When a chosen category was renamed, moved or archived since it was picked, Submit SHALL stop with "Categories changed while you were entering this receipt. Choose the item type again for: <descriptions>." and send nothing.

#### Scenario: Category renamed during entry
- **WHEN** an item's category "Dairy" is renamed by an Admin before the user submits
- **THEN** the page names that item in the "Categories changed" message and sends no request

### Requirement: Saving the receipt
Submit SHALL post the header with its occasion, each item's envelope override and current product choice, and no receipt-level envelope. It SHALL reuse the previous `clientRequestId` when the body is unchanged since the last attempt, and make a new one otherwise. On success it SHALL show "Receipt saved" and open `/receipts/<id>`. On failure it SHALL show the problem `detail`, or "Failed to create receipt.", as a toast and summary, and keep every entered value.

#### Scenario: Server rejects
- **WHEN** the server answers 400 with `detail` "Balance equation violated: ..."
- **THEN** the page shows that text and stays on `/receipts/new` with the draft intact

#### Scenario: Retry reuses the key
- **WHEN** a save fails and the user submits again without changing anything
- **THEN** the second request carries the same `clientRequestId` as the first

#### Scenario: Retry after an edit
- **WHEN** a save fails and the user changes an amount before submitting again
- **THEN** the second request carries a new `clientRequestId`

### Requirement: One save at a time
While a save is in flight the page SHALL refuse a second Submit and Cancel, show "Submitting...", and hold any in-app navigation. After success it SHALL go where a held navigation pointed, or else to the new receipt. After failure it SHALL ask the discard question for a held navigation. If the session ends during the save, the page SHALL neither toast nor navigate, and SHALL NOT block the redirect to sign-in.

#### Scenario: Double click
- **WHEN** the user clicks Submit Receipt twice before the first response
- **THEN** exactly one request is sent

#### Scenario: Navigation during save
- **WHEN** the user clicks the Reports link while the save is in flight and the save then succeeds
- **THEN** the page opens Reports instead of the new receipt

### Requirement: Unsaved-work guard
The draft SHALL live only on the page, and nothing SHALL be kept for a later visit. The page SHALL count as having data when any header field differs from its default or any transaction, item or adjustment exists. While it has data, an in-app navigation to another path SHALL open the discard dialog, and a reload or tab close SHALL trigger the browser's leave warning.

#### Scenario: Leave with data
- **WHEN** the user has added one item and clicks the Receipts link in the sidebar
- **THEN** the "Discard receipt?" dialog opens and the page stays put until the user chooses

#### Scenario: Leave an empty page
- **WHEN** nothing has been entered and the user clicks the Reports link
- **THEN** Reports opens without a dialog

### Requirement: Cancel and discard
Cancel on a page without data SHALL open `/receipts`. Cancel on a page with data SHALL open "Discard receipt?" with "Continue editing" and "Discard". Discard SHALL drop the draft and continue the held navigation, or open `/receipts`. Continue editing or Escape SHALL keep the draft and cancel the held navigation.

#### Scenario: Discard
- **WHEN** the user has entered a location, clicks Cancel and then Discard
- **THEN** the page opens `/receipts` and the draft is gone

#### Scenario: Continue editing
- **WHEN** the dialog opened from a blocked sidebar link and the user clicks Continue editing
- **THEN** the page stays on `/receipts/new` with the draft intact

### Requirement: Item unit price matches the server
The New Receipt line items and the receipt detail Add Item form SHALL refuse a unit price of 0 or less with "Unit price must be positive.", the server's message.

#### Scenario: Zero on the detail page
- **WHEN** the user enters unit price 0 in the receipt detail Add Item form and submits
- **THEN** the field shows "Unit price must be positive." and no request is sent
