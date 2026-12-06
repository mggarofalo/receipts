# receipt-balance Specification

## Purpose

Defines receipt arithmetic and balance: how line totals, the item subtotal, tax, adjustments and the expected total are computed, when a receipt's transactions count as balanced, and where an imbalance is blocked, warned about or reported. It covers the transaction-write balance check, the soft tax, adjustment and transaction-date warnings, the out-of-balance report, and the client's Balance Summary card, discrepancy banner and Reconcile sheet. It does not cover creating or editing the records themselves (`receipt-records`), the New Receipt form's submit check (`complete-receipt-entry`), or the trip response's shape (`occasions-and-trips`).

## Requirements

### Requirement: Line total rounding
The server SHALL compute a new or edited item's line total as quantity times unit price, rounded to cents with midpoint ties away from zero. It SHALL store the result with two decimal places. The client SHALL use the same rule for line previews and section sums.

#### Scenario: Midpoint rounds away from zero
- **WHEN** an item has quantity 0.5 and unit price 2.01
- **THEN** its line total is 1.01

#### Scenario: Each line rounds before summing
- **WHEN** a receipt has two items of quantity 0.5 and unit price 2.01
- **THEN** its item subtotal is 2.02, not 2.01

### Requirement: Receipt totals
The item subtotal SHALL be the sum of the receipt's live items' stored line totals. The adjustment total SHALL be the signed sum of its live adjustments. The expected total SHALL be item subtotal plus tax plus adjustment total, without rounding tax or adjustments again term by term. `GET /api/receipts-with-items` and `GET /api/trips` SHALL return these as `subtotal`, `adjustmentTotal` and `expectedTotal`.

#### Scenario: Signed adjustments
- **WHEN** a receipt has items totalling 40.00, tax 3.20, a coupon of -5.00 and a tip of 2.00
- **THEN** `adjustmentTotal` is -3.00 and `expectedTotal` is 40.20

### Requirement: Stored totals are authoritative on read
A stored line total SHALL be read as stored, even when it differs from a fresh calculation of quantity times unit price. Reads SHALL NOT rewrite it. The client SHALL show the server's subtotal and expected total rather than re-adding the rows it displays.

#### Scenario: Historical line total kept
- **WHEN** an imported item has quantity 2, unit price 3.00 and a stored line total of 1.00
- **THEN** the trip response counts 1.00 for that item in `subtotal`

### Requirement: List balance state
Each row of `GET /api/receipts` SHALL carry `itemSubtotal`, `adjustmentTotal`, `transactionTotal` (the sum of live transactions) and `expectedTotal`, rounded to cents with midpoint ties away from zero. `balanceState` SHALL be `noTransactions` when the receipt has no live transactions. Otherwise it SHALL be `balanced` when the expected and transaction totals differ by less than 0.005, and `outOfBalance` when they do not.

#### Scenario: No payments yet
- **WHEN** a receipt has items but no transactions
- **THEN** its `balanceState` is `noTransactions`

#### Scenario: One cent off
- **WHEN** a receipt's expected total is 25.00 and its transactions total 24.99
- **THEN** its `balanceState` is `outOfBalance`

### Requirement: Transaction writes must balance
Creating or updating transactions on an existing receipt SHALL succeed only if, after the change, the receipt's live transaction total is within 0.01 of its expected total. Otherwise the server SHALL return 400 with a validation problem whose `detail` contains "Balance equation violated: expected total (…) does not equal transaction total (…)", and SHALL save nothing. So the first transaction added to a receipt SHALL cover its whole expected total.

#### Scenario: Partial first payment rejected
- **WHEN** a receipt's expected total is 50.00 with no transactions, and a caller posts one transaction of 30.00
- **THEN** the server returns 400 with "Balance equation violated" in `detail`
- **AND** no transaction is saved

#### Scenario: Split payment in one batch
- **WHEN** the same receipt gets a batch of two transactions, 30.00 and 20.00
- **THEN** the server returns 200 and both are saved

#### Scenario: One-cent tolerance
- **WHEN** a receipt's expected total is 50.00 and a caller posts one transaction of 49.99
- **THEN** the server returns 200

#### Scenario: Update that breaks balance
- **WHEN** a balanced receipt has one 50.00 transaction and a caller changes it to 45.00
- **THEN** the server returns 400 and the transaction stays at 50.00

### Requirement: Transaction writes on one receipt are serialized
Concurrent transaction writes to one receipt SHALL each be checked against the receipt as the other left it, so they cannot together push the receipt out of balance. A trashed receipt SHALL count as missing.

#### Scenario: Two clients pay the same receipt at once
- **WHEN** a receipt's expected total is 50.00 and two clients each post a 50.00 transaction at the same moment
- **THEN** one request returns 200 and the other returns 400 with "Balance equation violated"

### Requirement: Balance tolerances
Four balance rules SHALL apply. Server transaction writes allow a gap up to 0.01. The New Receipt balance badge accepts a gap up to 0.01 (see `complete-receipt-entry`). Saved receipts, in the list, Balance Summary card and detail banner, flag a gap of 0.005 or more. The out-of-balance report and health count flag any non-zero gap.

#### Scenario: Saved as balanced, shown as unbalanced
- **WHEN** a receipt with expected total 50.00 is saved with one 49.99 transaction
- **THEN** the save succeeds, the list shows `outOfBalance`, the detail page shows "Unbalanced" and "Reconcile"
- **AND** the receipt appears in the out-of-balance report with `difference` 0.01

### Requirement: Other edits do not check balance
Creating, editing or deleting items and adjustments, editing a receipt's tax, and deleting transactions SHALL NOT run the balance check. These edits MAY leave a receipt out of balance. The receipt then shows as out of balance in the list, on the detail page and in the out-of-balance report.

#### Scenario: Item added after payment
- **WHEN** a balanced receipt with a 50.00 transaction gets a new 5.00 item
- **THEN** the item is saved with 200 and the receipt is now 5.00 out of balance

#### Scenario: Payment deleted
- **WHEN** the only transaction on a balanced receipt is deleted
- **THEN** the server returns 204 and the receipt's `balanceState` becomes `noTransactions`

### Requirement: Tax and adjustment warnings
`GET /api/receipts-with-items` and `GET /api/trips` SHALL return `warnings` that never block a save. When the item subtotal is above zero, the server SHALL warn on `TaxAmount` when tax divided by subtotal is below 0 or above 0.25. It SHALL warn on `AdjustmentTotal` when the absolute adjustment total is more than 10% of the subtotal. Both SHALL have severity 1 (Warning). A subtotal of zero or less SHALL produce neither warning.

#### Scenario: High tax
- **WHEN** a receipt has a subtotal of 10.00 and tax of 3.00
- **THEN** the response has a `TaxAmount` warning whose message starts "Tax rate (" and ends "is outside the typical 0–25% range"

#### Scenario: Large discount
- **WHEN** a receipt has a subtotal of 100.00 and adjustments totalling -15.00
- **THEN** the response has an `AdjustmentTotal` warning whose message ends "of subtotal) exceeds 10%"

#### Scenario: No items
- **WHEN** a receipt has no items and tax of 1.00
- **THEN** the response has no tax warning

### Requirement: Transaction date warning
`GET /api/trips` SHALL add one warning to its top-level `warnings` for each listed transaction whose date is strictly before the receipt date. The warning SHALL have `property` "Transaction.Date", severity 1 (Warning), and the message "Transaction on {transactionId} dated {transactionDate} is before receipt date {receiptDate}". These warnings SHALL follow the receipt's tax and adjustment warnings and SHALL never block a save.

#### Scenario: Payment before purchase
- **WHEN** a receipt dated 2026-03-05 has a transaction dated 2026-03-04
- **THEN** the trip's `warnings` include one "Transaction.Date" warning naming that transaction

#### Scenario: Same day or later
- **WHEN** a receipt's transactions are dated on or after the receipt date
- **THEN** the trip's `warnings` include no "Transaction.Date" warning

#### Scenario: Not on the receipt read
- **WHEN** the same receipt is read through `GET /api/receipts-with-items`
- **THEN** its `warnings` include no "Transaction.Date" warning

### Requirement: Out-of-balance report
`GET /api/reports/out-of-balance` SHALL list live receipts whose expected total minus live transaction total is not exactly zero, including receipts with no transactions. Each row SHALL carry `receiptId`, `location`, `date`, `itemSubtotal`, `taxAmount`, `adjustmentTotal`, `expectedTotal`, `transactionTotal` and `difference`. `difference` SHALL be expected minus transaction total. `totalDiscrepancy` SHALL sum the absolute differences of all matching receipts.

#### Scenario: Unpaid receipt is reported
- **WHEN** a receipt has items totalling 12.00 and no transactions
- **THEN** it appears with `transactionTotal` 0 and `difference` 12.00

#### Scenario: Overpaid receipt
- **WHEN** a receipt's expected total is 20.00 and its transactions total 20.50
- **THEN** it appears with `difference` -0.50 and adds 0.50 to `totalDiscrepancy`

#### Scenario: Trashed receipt excluded
- **WHEN** an out-of-balance receipt is moved to the trash
- **THEN** it no longer appears and no longer counts in `totalCount`

### Requirement: Out-of-balance report parameters
The report SHALL accept `sortBy` `date` (default) or `difference`, and `sortDirection` `asc` (default) or `desc`, both ignoring case. `page` SHALL start at 1 and default to 1. `pageSize` SHALL be 1 to 100 and default to 50. Rows SHALL tie-break on receipt id ascending. `totalCount` SHALL count all matching receipts. An invalid value SHALL return 400 with a `detail`.

#### Scenario: Largest shortfall first
- **WHEN** a caller requests `GET /api/reports/out-of-balance?sortBy=difference&sortDirection=desc`
- **THEN** the receipt with the largest positive difference comes first

#### Scenario: Bad sort column
- **WHEN** a caller requests `sortBy=amount`
- **THEN** the server returns 400 with detail "Invalid sortBy 'amount'. Allowed: date, difference"

#### Scenario: Page size too large
- **WHEN** a caller requests `pageSize=101`
- **THEN** the server returns 400 with detail "pageSize must be between 1 and 100"

#### Scenario: Page zero
- **WHEN** a caller requests `page=0`
- **THEN** the server returns 400 with detail "page must be at least 1"

### Requirement: Out-of-balance count in the health summary
`GET /api/reports/health-summary` SHALL return `outOfBalanceCount`, counted with the same rule as the out-of-balance report. The Reports page SHALL show it on the Out of Balance card as "N out-of-balance receipt(s)".

#### Scenario: Count matches the report
- **WHEN** the out-of-balance report has `totalCount` 4
- **THEN** the health summary's `outOfBalanceCount` is 4

### Requirement: Client discrepancy rule
On a saved receipt, the client SHALL treat the expected total and the transaction total as discrepant when they differ by 0.005 or more, or when either is not a finite number. The reconciliation amount SHALL be the transaction total minus the expected total, rounded to cents with midpoint ties away from zero. A reconciliation amount of zero SHALL mean there is nothing to reconcile.

#### Scenario: Tolerated cent still shows
- **WHEN** a saved receipt's expected total is 25.00 and its transactions total 25.01
- **THEN** the client shows a discrepancy and offers a reconciliation amount of 0.01

### Requirement: Balance Summary card
The Receipt detail page SHALL show a Balance Summary card with Subtotal, Tax, Adjustments and Expected Total from the server's totals. When the receipt has at least one transaction, the card SHALL also show the transactions total and a "Balanced" badge, or "Unbalanced" when the client discrepancy rule is met. With no transactions it SHALL show neither.

#### Scenario: Unbalanced badge
- **WHEN** a receipt's expected total is 30.00 and its one transaction is 28.00
- **THEN** the card shows "Transactions Total: $28.00" and an "Unbalanced" badge

#### Scenario: No transactions
- **WHEN** a receipt has no transactions
- **THEN** the card shows only the four totals

### Requirement: Discrepancy banner on the detail page
The detail page SHALL show a warning banner when the receipt has validation warnings, or when it has at least one transaction and the client discrepancy rule is met. The banner SHALL list the warnings when there are any, and otherwise say "Receipt total doesn’t match the linked transactions." It SHALL show a "Reconcile" button only when the totals are discrepant.

#### Scenario: Mismatch only
- **WHEN** a receipt with no warnings is 2.00 out of balance with one transaction
- **THEN** the banner says "Receipt total doesn’t match the linked transactions." and shows "Reconcile"

#### Scenario: Warning only
- **WHEN** a balanced receipt has a tax-rate warning
- **THEN** the banner lists the warning and has no Reconcile button

### Requirement: Reconcile sheet
"Reconcile" SHALL open a modal titled "Reconcile receipt" showing the receipt total, the transactions total and the signed difference. Its only fix SHALL be one new adjustment of the reconciliation amount, posted to `POST /api/receipts/{id}/adjustments`. "Create adjustment" SHALL stay disabled until a type is picked, and for type `other` until a description is typed. The sheet SHALL close on success. Escape, Cancel, the close button and a click outside SHALL close it without saving.

#### Scenario: Balance a shortfall with a discount
- **WHEN** a receipt's expected total is 52.00, its transactions total 50.00, and the person picks "discount" and chooses "Create adjustment"
- **THEN** the client creates a discount adjustment of -2.00 and the receipt becomes balanced

#### Scenario: Type required
- **WHEN** the sheet opens with no type picked
- **THEN** "Create adjustment" is disabled

#### Scenario: Other needs a description
- **WHEN** the person picks type "other" and leaves the description empty
- **THEN** the sheet shows "A description is required for the “other” type." and "Create adjustment" stays disabled

#### Scenario: Nothing to reconcile
- **WHEN** the reconciliation amount is zero
- **THEN** the sheet says "Receipt is balanced" and offers no Create button

### Requirement: Out-of-balance report page
The report at `/reports?report=out-of-balance` SHALL show the receipt count, the total discrepancy, and a table of Date, Location, Item Total, Tax, Adjustments, Expected Total, Actual Total and Difference. Date and Difference SHALL be sortable. Sort and page SHALL live in the URL, and malformed values SHALL fall back to the defaults. Clicking a row or its View button SHALL open `/receipts/{receiptId}`.

#### Scenario: Open a receipt from the report
- **WHEN** a person clicks a report row
- **THEN** the app navigates to that receipt's detail page

#### Scenario: Bad sort in the URL
- **WHEN** the page opens with `sortBy=amount`
- **THEN** it sorts by date ascending instead of failing

### Requirement: Out-of-balance report export and states
"Export CSV" SHALL download every matching row in the current sort, fetched 100 rows at a time, with the receipt id in the last column. With no matching receipts, the page SHALL say "All receipts are balanced. No discrepancies found." A load failure SHALL show "Failed to load out-of-balance report."

#### Scenario: Nothing out of balance
- **WHEN** the report has `totalCount` 0
- **THEN** the page shows "All receipts are balanced. No discrepancies found."

#### Scenario: Export all pages
- **WHEN** 230 receipts are out of balance and the person chooses "Export CSV"
- **THEN** the client fetches three pages of 100 and downloads 230 rows

### Requirement: Balance breakdown in the Receipts list
Expanding a row on the Receipts page SHALL show its balance equation: Subtotal, then Tax and Adjustments with their signs when each is 0.005 or more in size, equals Expected. It SHALL also show the payments total, the payment summary, and "Reconciliation:" followed by "Balanced", "Out of balance" or "No transactions" from the row's `balanceState`.

#### Scenario: Negative adjustments shown as minus
- **WHEN** a person expands a receipt with subtotal 40.00, tax 0 and adjustments -3.00
- **THEN** the equation reads Subtotal $40.00 − Adjustments $3.00 = Expected $37.00, with no Tax term
