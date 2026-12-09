# ynab-transaction-push Specification

## Purpose

Defines how a receipt's payments are pushed to YNAB as new transactions, split by YNAB category, and how the outcome of each send is recorded and shown. It covers the single and bulk push endpoints, the per-transaction sync records, receipt sync statuses, the split comparison, the push-event feed, and the client parts that push and show sync status. It does not cover the YNAB token, budget selection, account mappings, rate-limit status or the `/api/ynab/status` health snapshot (`ynab-connection`), envelope-to-category links (`envelope-catalog`), how an item's envelope is fixed (`envelope-attribution`), or memo matching (`ynab-memo-sync`).

## Requirements

### Requirement: Access and configuration
Every endpoint in this spec SHALL accept any authenticated caller, by JWT or API key, in any role. A request without credentials SHALL get 401. `POST /api/ynab/push-transactions`, `POST /api/ynab/push-transactions/bulk` and `GET /api/ynab/receipts/{receiptId}/split-comparison` SHALL return a bodiless 503, without calling YNAB, when no YNAB token is configured.

#### Scenario: No token
- **WHEN** `YNAB_PAT` is not set and a `User` sends `POST /api/ynab/push-transactions` for a valid receipt
- **THEN** the server returns 503 with no body and sends nothing to YNAB

#### Scenario: Unauthenticated
- **WHEN** a request to `POST /api/ynab/push-transactions` carries no credentials
- **THEN** the server returns 401

### Requirement: Push request validation
A push body SHALL need a non-empty `receiptId`. A bulk push body SHALL need 1 to 100 `receiptIds`, none empty. A body that fails these checks SHALL return 400 with a validation problem document whose `detail` joins the messages, and nothing SHALL be pushed.

#### Scenario: Too many receipts
- **WHEN** a caller sends `POST /api/ynab/push-transactions/bulk` with 101 receipt IDs
- **THEN** the server returns 400 with `detail` "Cannot push more than 100 receipts at once."

#### Scenario: Empty bulk list
- **WHEN** a caller sends a bulk push with no receipt IDs
- **THEN** the server returns 400 with `detail` "At least one receipt ID is required."

#### Scenario: Empty receipt ID
- **WHEN** a caller pushes with `receiptId` 00000000-0000-0000-0000-000000000000
- **THEN** the server returns 400 with `detail` "Receipt ID must not be empty."

### Requirement: Push response and status codes
A push SHALL answer with a push result, not a problem document. It SHALL hold `success`, `operationStatus` (`pending`, `synced`, `failed` or `unknown`), `pushedTransactions`, `error`, `unmappedCategories` and `itemsWithoutEnvelope`. A pushed transaction SHALL hold `localTransactionId`, `ynabTransactionId`, `milliunits` and `subTransactionCount`. The single push SHALL return 200 when `success` is true and 400 with the same body when it is false.

#### Scenario: Successful push
- **WHEN** a receipt with one $25.00 payment is pushed and YNAB accepts it
- **THEN** the server returns 200 with `success` true, `operationStatus` `synced`, and one pushed transaction with `milliunits` -25000

#### Scenario: Refused push
- **WHEN** a receipt's only item has no envelope
- **THEN** the server returns 400 with `success` false, `operationStatus` `failed` and an `error`, and the body is not a problem document

### Requirement: Push preflight refusals
Before it sends anything, a push SHALL check the receipt, its currency, items, payments, the selected budget, envelopes, account mappings and the split. A failed check SHALL return 400 with `success` false, `operationStatus` `failed` and an `error`. It SHALL create no sync record, write no push event and make no YNAB call. Only payments still to be sent SHALL need an account mapping.

#### Scenario: Missing or trashed receipt
- **WHEN** a caller pushes a receipt ID that does not exist or is in the trash
- **THEN** the server returns 400 with `error` "Receipt not found." and not 404

#### Scenario: Not USD
- **WHEN** the receipt's tax or any item is in a currency other than USD
- **THEN** the push returns 400 with `error` "Only USD receipts are supported for YNAB sync."

#### Scenario: Nothing to push
- **WHEN** the receipt has items but no payments
- **THEN** the push returns 400 with `error` "Receipt has no transactions."

#### Scenario: No budget
- **WHEN** no YNAB budget is selected
- **THEN** the push returns 400 with `error` "No YNAB budget selected."

#### Scenario: Unmapped account
- **WHEN** an unsent payment's account has no YNAB account mapping in the selected budget
- **THEN** the push returns 400 with `error` "Some transaction accounts are not mapped to YNAB accounts." and no sync record is created

### Requirement: Every item needs an envelope linked to a YNAB category
A push SHALL map each item to the YNAB category linked to the item's recorded envelope in the selected budget. It SHALL use the envelope only, never the item's classification. Items with no envelope SHALL be listed by description in `itemsWithoutEnvelope`. Envelopes with no YNAB category SHALL be listed once each by name in `unmappedCategories`.

#### Scenario: Two items share an unmapped envelope
- **WHEN** two items both record envelope "Gas", which has no YNAB category in the selected budget
- **THEN** the push returns 400 with `unmappedCategories` ["Gas"] and `error` "Unmapped envelopes found."

#### Scenario: Items without an envelope
- **WHEN** items "Dish soap" and "Batteries" have no envelope and every other item is mapped
- **THEN** the push returns 400 with `itemsWithoutEnvelope` ["Batteries", "Dish soap"] and `error` "Some items have no envelope."

#### Scenario: Both problems
- **WHEN** one item has no envelope and another's envelope is unmapped
- **THEN** the `error` is "Some items have no envelope, and some envelopes are not linked to a YNAB category."

### Requirement: Category amounts include tax and adjustments
The push SHALL group items by YNAB category and sum their totals. Each category SHALL get a share of the receipt tax and of the adjustment total, in proportion to its share of the item total. Amounts SHALL become milliunits by multiplying by 1,000 and rounding half away from zero. Local spending (positive) SHALL become a YNAB outflow (negative), and a negative local amount SHALL become an inflow.

#### Scenario: Tax spread across two categories
- **WHEN** a receipt has $60.00 of items in "Groceries", $40.00 in "Household", $8.00 tax and one $108.00 payment
- **THEN** the YNAB transaction has amount -108000 with subtransactions "Groceries" -64800 and "Household" -43200

#### Scenario: Two envelopes linked to one category
- **WHEN** envelopes "Food" and "Snacks" are both linked to YNAB category "Groceries"
- **THEN** their items form one "Groceries" subtransaction

### Requirement: Multiple payments are filled in order
The push SHALL order payments by absolute amount, largest first, and categories by absolute item total, largest first. It SHALL fill each payment from the categories in turn, splitting a category where it crosses into the next payment. The last payment SHALL take whatever remains. Rounding differences SHALL go one milliunit at a time to the largest subtransactions, so each payment's subtransactions sum to its amount.

#### Scenario: Card and gift card
- **WHEN** the $108.00 receipt above is paid $100.00 by card and $8.00 by gift card
- **THEN** the card transaction has "Groceries" -64800 and "Household" -35200, and the gift card transaction has "Household" -8000

### Requirement: Payments that do not fit the receipt are refused
A payment whose subtransactions miss its amount by more than the greater of 10 milliunits and its subtransaction count SHALL refuse the push with a "Rounding remainder" error. A payment left with no category to fill SHALL refuse the push with a "could not be categorized" error. Both SHALL be preflight refusals.

#### Scenario: Payments exceed the receipt
- **WHEN** the $108.00 receipt is paid $100.00 and $10.00
- **THEN** the push returns 400 with an `error` starting "Rounding remainder (-2000) exceeds safety bound (10)" and nothing is sent

### Requirement: What a pushed transaction contains
Each payment SHALL become one new YNAB transaction in the selected budget. Its account SHALL be the mapped YNAB account and its date the payment date. Its payee SHALL be the receipt location. It SHALL be unapproved and "uncleared", and SHALL carry no `import_id`. One category SHALL set the parent `category_id`. Several SHALL send subtransactions with amount and category and no memo, and a null parent category.

#### Scenario: Single-category payment
- **WHEN** a Costco receipt with one "Groceries" item and one payment dated 2026-03-14 is pushed
- **THEN** YNAB receives an unapproved, uncleared transaction dated 2026-03-14 with payee "Costco", the "Groceries" `category_id`, no subtransactions and no `import_id`

### Requirement: The push memo carries a recovery reference
A pushed transaction's memo SHALL be "[Receipts push:{key}] Receipt: {location} ({receipt date as yyyy-MM-dd})", cut to 200 characters. `{key}` SHALL be "YNAB" followed by the payment ID as 32 lowercase hex digits. The reference SHALL always stay whole at the start.

#### Scenario: Memo
- **WHEN** payment 0b7e5a12-3c4d-4e5f-8a9b-0c1d2e3f4a5b on a Costco receipt dated 2026-03-14 is pushed
- **THEN** its memo is "[Receipts push:YNAB0b7e5a123c4d4e5f8a9b0c1d2e3f4a5b] Receipt: Costco (2026-03-14)"

#### Scenario: Long location
- **WHEN** the receipt location is 300 characters long
- **THEN** the memo is cut to 200 characters and still starts with the complete reference

### Requirement: A transaction already in YNAB is never sent again
A push SHALL skip every payment already in YNAB for the selected budget, and SHALL never change a YNAB transaction it skips (see `envelope-attribution`, "Pushing never rewrites YNAB"). A payment counts as already in YNAB when its push record is `synced`. It also counts when its memo record is `synced` or bound to a YNAB transaction, unless its push record is `unknown` or is `pending` after a started send.

#### Scenario: Retry after a partial push
- **WHEN** payment A was synced and payment B failed, and the receipt is pushed again
- **THEN** only B is sent, and A's YNAB transaction is untouched

#### Scenario: Matched by memo sync
- **WHEN** memo sync bound payment A to an existing YNAB transaction, and payment B has no record
- **THEN** a push sends only B

#### Scenario: Everything already there
- **WHEN** every payment of a receipt is synced and its envelope links have since been removed
- **THEN** pushing again returns 200 with `success` true and no pushed transactions, and makes no YNAB call

### Requirement: The first send's request is kept and reused
Before a payment's first send, its push record for the selected budget SHALL exist in status `pending`. Every retry of a `pending` or `unknown` payment SHALL re-send or look up the original request, not one recomputed from the current receipt, even after the receipt, envelopes or mappings change. When every payment is already in YNAB or has a saved request it keeps, the push SHALL skip the envelope and account checks.

#### Scenario: Receipt edited after a failed send
- **WHEN** a send timed out (`unknown`), the payment is then edited from $20.00 to $22.00, and the receipt is pushed again
- **THEN** the push looks up the saved -20000 request by its memo reference and sends nothing new

#### Scenario: Record from before tracking
- **WHEN** a payment has an unsynced push record with no saved request
- **THEN** the record is marked `unknown`, nothing is sent, and the push returns 400 with `error` "This YNAB attempt predates immutable operation tracking and cannot be retried automatically. Review the destination transaction before resolving it."

### Requirement: Outcome of a send
When YNAB accepts a send, the push record SHALL become `synced` with the YNAB transaction ID and the sync time. A failure SHALL make it `failed` with the reason only when the create was definitely rejected or never started, and no earlier attempt's outcome is uncertain. Every other failure SHALL make it `unknown`. Definite and uncertain failures are defined in `ynab-connection` ("Definite and uncertain YNAB failures").

#### Scenario: YNAB rejects the request
- **WHEN** YNAB answers 400 to a send
- **THEN** the record becomes `failed`, and the push returns 400 with `operationStatus` `failed`

#### Scenario: Timeout
- **WHEN** a send times out with no answer
- **THEN** the record becomes `unknown`, and the push returns 400 with `operationStatus` `unknown` and an `error` containing "YNAB may have accepted the transaction"

#### Scenario: Lookup fails before a re-send
- **WHEN** an earlier send is `unknown` and the retry's lookup fails before any create starts
- **THEN** the record stays `unknown`, not `failed`

#### Scenario: Accepted but not recorded
- **WHEN** YNAB accepts a send but the record cannot be updated
- **THEN** the push returns 200 with `success` true, `operationStatus` `unknown` and an `error` starting "YNAB transaction created but sync record update failed"

### Requirement: Retries look the send up before sending again
Every retry SHALL first look for the earlier send. It SHALL search the saved account for non-deleted transactions dated from one day before the saved date, whose memo holds the reference or whose `import_id` equals the key. One match SHALL make the record `synced` with nothing sent. More than one SHALL refuse with "Multiple YNAB transactions contain the saved operation reference. Review them before retrying."

#### Scenario: Lost response found on retry
- **WHEN** a send timed out but YNAB had created the transaction, and the receipt is pushed again
- **THEN** the push finds it by its memo reference, records it as `synced`, and sends no second transaction

### Requirement: An uncertain send is never sent again
When a retry does not find the earlier send, a `failed` record SHALL send its rebuilt request (see "A failed send is rebuilt on retry"). An `unknown` record, or a `pending` record whose send had started, SHALL NOT be sent. It SHALL stay `unknown` with an error saying the earlier send could not be found by its saved reference, until a person settles it (see "Settling a push that needs review").

#### Scenario: Reference edited away
- **WHEN** an `unknown` record's memo reference was removed in YNAB and the receipt is pushed again
- **THEN** nothing is sent, the record stays `unknown`, and the push returns 400 with `operationStatus` `unknown`

### Requirement: Conflicts and double binding
When YNAB answers 409 to a send, the push SHALL look the send up as on a retry. Found SHALL make the record `synced`; not found SHALL make it `unknown`. The push SHALL never bind one YNAB transaction to two payments of the same receipt. A found transaction already bound to another payment SHALL make the record `failed` with a double-bind error.

#### Scenario: Found transaction belongs to a sibling
- **WHEN** a retry's lookup returns the YNAB transaction already synced for another payment on the same receipt
- **THEN** the record becomes `failed` with an `error` containing "refusing to double-bind local transaction", and the push returns 400

### Requirement: A failed payment stops the push
A push SHALL send a receipt's payments one at a time. When a send fails, the push SHALL stop and return 400 with `success` false and an `error` of "Failed to push YNAB transaction for local transaction {id}: {reason}". `pushedTransactions` SHALL list the payments synced earlier in the same push. Later payments SHALL stay unsent.

#### Scenario: Second of three payments fails
- **WHEN** a receipt has three payments and YNAB rejects the second
- **THEN** the push returns 400 listing the first payment in `pushedTransactions`, and the third is not sent

### Requirement: One send per payment at a time
Only one push at a time SHALL send a given payment. A push that finds another push sending the payment SHALL NOT send. It SHALL report the record's current status. When that status is `synced` it SHALL succeed; otherwise it SHALL fail with "The YNAB operation claim changed while processing local transaction {id}. Refresh its status before retrying."

#### Scenario: Double click
- **WHEN** two pushes of the same receipt run at once
- **THEN** YNAB receives one transaction per payment, and the slower push reports the claim message or success

### Requirement: Sync state belongs to the selected budget
A push SHALL read the selected budget once and use it throughout. Push records, receipt sync statuses, per-transaction sync status and split comparisons SHALL use only records for the selected budget. Changing the budget SHALL NOT delete or change records for another budget.

#### Scenario: Switching budgets
- **WHEN** a receipt was synced to budget A and the user selects budget B
- **THEN** the receipt reads `notSynced`, and pushing it creates a new transaction in budget B while budget A's record is kept

### Requirement: Bulk push
`POST /api/ynab/push-transactions/bulk` SHALL return 200 with `results`: one `{ receiptId, result }` per requested ID, in request order, where `result` is a push result. It SHALL read the selected budget once and push the receipts to it one at a time. One receipt's failure SHALL NOT stop the others or change the 200.

#### Scenario: One bad receipt
- **WHEN** a bulk push has 3 receipts and the second has an unmapped envelope
- **THEN** the server returns 200, the first and third are pushed, and the second's result has `success` false and `unmappedCategories`

#### Scenario: No budget
- **WHEN** no budget is selected and 2 receipts are bulk-pushed
- **THEN** both results fail with "No YNAB budget selected."

#### Scenario: Unexpected error
- **WHEN** pushing one receipt throws an unexpected error
- **THEN** that result's `error` starts "Unexpected error:" and the next receipt is still pushed

### Requirement: Bulk push checks the rate limit first
Before each receipt in a bulk push, the server SHALL check that the local rate-limit budget covers 2 YNAB requests. Once it does not, that receipt and every later one SHALL fail without any YNAB call. The `error` SHALL start "YNAB API rate limit would be exceeded. {remaining}/{max} requests remaining." and add " Try again after {HH:mm:ss} UTC." when the reset time is known. A single push SHALL NOT be checked.

#### Scenario: Quota nearly spent
- **WHEN** 10 of 200 requests remain, a caller bulk-pushes 6 receipts, and each push uses 2 requests
- **THEN** the server returns 200, the first 5 receipts are pushed, and the sixth result has `success` false with an `error` starting "YNAB API rate limit would be exceeded. 0/200 requests remaining."

#### Scenario: Pressing again continues
- **WHEN** a bulk push stopped at the rate limit and the user pushes all receipts again after the window resets
- **THEN** the receipts already pushed cost no YNAB request and the rest are pushed

### Requirement: Sends are not retried automatically
A transaction send SHALL never be retried automatically; a retry happens only when someone pushes again. Retries of YNAB reads and the circuit breaker are defined in `ynab-connection` ("Safe retries and the circuit breaker").

#### Scenario: 429 on a send
- **WHEN** YNAB answers 429 to a transaction send
- **THEN** the send is not retried, and the record becomes `failed`

### Requirement: Push events
Each send outcome SHALL append one `Push` event, including a send found by lookup. The event SHALL hold the receipt ID, payment ID, `success`, error message, and the HTTP status and `X-Request-Id` of the latest YNAB response in that request. Preflight refusals, skipped payments and claim conflicts SHALL write no event. Failing to write an event SHALL NOT change the push result.

#### Scenario: Partial push events
- **WHEN** a push syncs payment A and YNAB rejects payment B with 400
- **THEN** two `Push` events are written: A with `success` true, and B with `success` false and `httpStatus` 400

### Requirement: Event feed
`GET /api/ynab/events` SHALL return 200 with `data`, `total`, `offset` and `limit`, covering every user's events. Each event SHALL hold `id`, `occurredAt`, `eventType` ("Push" or "Validate"), `receiptId`, `transactionId`, `httpStatus`, `success`, `errorMessage` and `requestId`. Defaults SHALL be `offset` 0, `limit` 50, newest first.

#### Scenario: Another user's push
- **WHEN** user A pushes a receipt and user B reads the event feed
- **THEN** B sees A's `Push` events

### Requirement: Filtering and paging events
The feed SHALL take `limit` from 1 to 500 and a non-negative `offset`. `sortBy` SHALL accept `occurredAt`, `eventType`, `success` and `httpStatus` in any case; any other value SHALL fall back to newest first. `outcome` SHALL accept `success` or `failure` in any case. `dateFrom` SHALL be inclusive and `dateTo` SHALL include its whole day. Bad values SHALL return 400 with a problem `detail`.

#### Scenario: Bad outcome
- **WHEN** a caller sends `GET /api/ynab/events?outcome=partial`
- **THEN** the server returns 400 with `detail` "outcome must be 'success' or 'failure'"

#### Scenario: Bad limit
- **WHEN** a caller sends `limit=501`
- **THEN** the server returns 400 with `detail` "limit must be between 1 and 500"

#### Scenario: Whole end day
- **WHEN** a caller sends `dateTo=2026-03-14T00:00:00Z`
- **THEN** events up to the end of 2026-03-14 UTC are included

### Requirement: Receipt sync status
`GET /api/ynab/receipt-sync-statuses?receiptIds=...` SHALL return 200 with one `{ receiptId, syncStatus }` per requested ID, in request order. `syncStatus` SHALL be the least settled of the receipt's payments, ranked `unknown`, `failed`, `pending`, `notSynced`, then `synced`. A receipt with no payments, an unknown receipt ID, or no selected budget SHALL read `notSynced`.

#### Scenario: Partial push
- **WHEN** a receipt has payment A `synced` and payment B with no record
- **THEN** the receipt reads `notSynced`

#### Scenario: Unknown wins
- **WHEN** one payment is `failed` and another is `unknown`
- **THEN** the receipt reads `unknown`

### Requirement: A payment's sync status
A payment with no records SHALL count as `notSynced`. A payment already in YNAB SHALL count as its memo record's status, or `synced` when it has no memo record. Any other payment SHALL count as the less settled of its push and memo records.

#### Scenario: Memo write still open
- **WHEN** a payment's push record is `synced` and its memo record is `failed`
- **THEN** the payment counts as `failed`

#### Scenario: Matched but push uncertain
- **WHEN** a payment's memo record is bound and its push record is `unknown`
- **THEN** the payment counts as `unknown`

### Requirement: Per-transaction sync record
`GET /api/ynab/sync-status/{transactionId}?syncType=transactionPush|memoUpdate` SHALL return 200 with the payment's record of that type in the selected budget. It SHALL hold `id`, `localTransactionId`, `ynabTransactionId`, `ynabBudgetId`, `ynabAccountId`, `syncType`, `syncStatus`, `syncedAtUtc`, `lastError`, `createdAt` and `updatedAt`. It SHALL return a bodiless 404 when there is no such record or no budget is selected.

#### Scenario: Never pushed
- **WHEN** a caller asks for the `transactionPush` record of a payment that was never pushed
- **THEN** the server returns 404 with no body

### Requirement: Split comparison
`GET /api/ynab/receipts/{receiptId}/split-comparison` SHALL return 200 with the split a push would compute now beside what YNAB holds. When a push guard fails, or any payment's account is unmapped, it SHALL set `canComputeExpected` false with `expectedUnavailableReason`, `unmappedCategories` and `itemsWithoutEnvelope`. Otherwise each `transactionComparisons` entry SHALL hold `localTransactionId`, `accountName`, `totalMilliunits`, `expected`, `actual` and `matches`.

#### Scenario: Not yet pushed
- **WHEN** a receipt with mapped envelopes and accounts has never been pushed
- **THEN** the comparison has `canComputeExpected` true, `expected` lines, and null `actual` and `matches`

#### Scenario: Unmapped envelope
- **WHEN** an item's envelope "Gas" is not linked to a YNAB category
- **THEN** the comparison returns 200 with `canComputeExpected` false, `expectedUnavailableReason` "Unmapped envelopes found." and `unmappedCategories` ["Gas"]

### Requirement: Comparing with YNAB
For a payment whose push record is `synced`, the comparison SHALL read the YNAB transaction and list its lines as `actual`. Each line SHALL hold `ynabCategoryId`, `categoryName` ("(unknown)" when YNAB gives no name) and `milliunits`. `matches` SHALL be true when both sides hold the same category and amount pairs in any order. A failed read SHALL set `actualFetchError` and SHALL NOT fail the request.

#### Scenario: Edited in YNAB
- **WHEN** a synced transaction's "Household" subtransaction was changed in YNAB from -43200 to -40000
- **THEN** that entry has `matches` false

#### Scenario: Deleted in YNAB
- **WHEN** a synced transaction was deleted in YNAB
- **THEN** that entry has `actualFetchError` "YNAB transaction not found."

### Requirement: Split comparison category view
The comparison SHALL take `categoryView`: `asClassified` (default) or `currentHierarchy`. Any other value SHALL return 400 with `detail` "categoryView must be asClassified or currentHierarchy". With `currentHierarchy`, items with envelope source `default` or no envelope SHALL use their type's current default envelope; it SHALL return `capturedCurrentRevisionId`. The view SHALL NOT change what a push sends.

#### Scenario: Preview after a default changed
- **WHEN** an item with source `default` records "Groceries", and its type's default is now "Food"
- **THEN** the `currentHierarchy` view expects it under "Food"'s YNAB category, while `asClassified` expects "Groceries"

### Requirement: Receipt detail YNAB card
The receipt detail page SHALL show a "YNAB" card only when YNAB is configured and a budget is selected. Its "Transaction sync" section SHALL show a push button and a sync badge. The badge SHALL read "Synced", "Pending", "Failed", "Needs Review" (for `unknown`) or "Not Synced". When the connection or budget cannot be read, the page SHALL say "YNAB is temporarily unavailable. Receipt editing is still available." with a retry.

#### Scenario: Unknown status
- **WHEN** a receipt's stored status is `unknown`
- **THEN** the badge reads "Needs Review" and "Push to YNAB" stays enabled

#### Scenario: No token
- **WHEN** YNAB is not configured
- **THEN** the receipt detail page shows no YNAB card and no YNAB chip

### Requirement: Push button states
The push button SHALL read "Push to YNAB", "Pushing to YNAB..." while sending, "Pushed to YNAB" after a synced push, or "Already pushed" when the status is `synced`. It SHALL be disabled while sending, when the status is `synced`, when the receipt has no payments, and while the stored status is loading or unavailable.

#### Scenario: Already synced
- **WHEN** a receipt's stored status is `synced`
- **THEN** the button reads "Already pushed" and is disabled

### Requirement: Push feedback in the client
After a push answered with 200, the client SHALL toast `error` as a warning when it is present. With no `error`, it SHALL toast "YNAB push status needs review before retrying" for `pending` or `unknown`, else "Pushed {n} transaction(s) to YNAB". A push answered with an error status other than a refused push (see "Refused push in the client") SHALL show one inline alert and no toast. The push response SHALL stand only until a newer stored status is read.

#### Scenario: Synced with splits
- **WHEN** a push returns 200 with two pushed transactions, one with 3 subtransactions
- **THEN** the card shows "2 transaction(s) pushed with category splits"

#### Scenario: Refused push in the browser
- **WHEN** the user clicks "Push to YNAB" and the server answers 400 with a push result whose `error` is "Unmapped envelopes found."
- **THEN** the card shows "Unmapped envelopes found." instead of a generic failure, and the client toasts it

#### Scenario: Other error answer
- **WHEN** the server answers a push with a 400 problem document
- **THEN** the card shows one alert with its `detail` and no toast

### Requirement: Sync status in lists and polling
The receipts list and receipt detail SHALL show a YNAB chip per receipt: synced, pending, error (for `failed` or `unknown`) or none. When statuses cannot be read, the chip SHALL show unavailable, titled "Last known: {label}" if one was read. Statuses SHALL be fresh for 30 seconds. While any shown receipt is `pending`, the client SHALL re-read every 10 seconds. It SHALL also re-read after push, memo and review actions and on sync record or sync event changes.

#### Scenario: Pending settles
- **WHEN** a receipt shows pending
- **THEN** the client re-reads its status every 10 seconds until it is no longer `pending`

#### Scenario: Unknown waits for a person
- **WHEN** the only shown receipt is `unknown`
- **THEN** the client does not re-read its status on a timer

### Requirement: Bulk push in the client
The client SHALL offer bulk push in three places: "Push All to YNAB" on the YNAB settings page's "Bulk YNAB Sync" card (shown once a budget is selected), "Push to YNAB" in the receipts list selection bar, and the command palette action "Sync YNAB Now". The settings card and the palette SHALL send every receipt ID; the list SHALL send the selected IDs. The client SHALL send at most 100 IDs per request, one request after another, and combine the results in order as one bulk result.

#### Scenario: Command palette with nothing to push
- **WHEN** the user runs "Sync YNAB Now" and there are no receipts
- **THEN** the client shows "No receipts to sync" and sends no push

#### Scenario: Incomplete receipt list
- **WHEN** the settings card loaded fewer receipt IDs than the server reported
- **THEN** "Push All to YNAB" is disabled and the card explains that bulk actions are disabled

#### Scenario: More than 100 receipts
- **WHEN** the user presses "Push All to YNAB" with 250 receipts
- **THEN** the client sends requests of 100, 100 and 50 IDs in turn, the button shows "Pushing to YNAB... 100/250" between them, and the results cover all 250

### Requirement: Bulk push results in the client
After a bulk push, the client SHALL count `synced` results as succeeded, `pending` and `unknown` as needing review, and the rest as failed. It SHALL toast the counts and the distinct unmapped envelopes and items without envelope. The settings card SHALL also show count badges and an alert per receipt with an `error`. The receipts list SHALL deselect only receipts whose result is `synced`.

#### Scenario: Mixed bulk result
- **WHEN** a bulk push of 3 receipts returns 2 `synced` and 1 `failed` with `unmappedCategories` ["Gas"]
- **THEN** the toast reads "Pushed 2/3 receipt(s); 1 failed. Unmapped envelopes: Gas. Link their envelopes in YNAB Settings."
- **AND** in the receipts list only the failed receipt stays selected

### Requirement: YNAB activity page
The `/ynab` page's "Recent activity" section SHALL list events newest first, with sortable Time, Type and Outcome columns and HTTP, Receipt and Detail columns. Receipt SHALL link to `/receipts/{id}`, showing the first 8 characters. An outcome filter SHALL offer "All outcomes", "Success" and "Failure"; changing it SHALL return to page 1. Empty, it SHALL say "No YNAB activity yet." The page frame and its not-configured state are in `ynab-connection`.

#### Scenario: Filter to failures
- **WHEN** the user on page 3 chooses "Failure"
- **THEN** the page reloads events with `outcome=failure` from page 1

#### Scenario: Feed unavailable
- **WHEN** the events request fails
- **THEN** the page shows "Recent YNAB activity is unavailable. Any events shown are last known." with a retry

### Requirement: Refused push in the client
When the server answers a single push with 400 and a push-result body, the client SHALL treat that body as the push's outcome. It SHALL toast `error` as a warning for `pending` or `unknown`, and as an error otherwise. The card SHALL show the `error`, the unmapped envelopes and the items without an envelope.

#### Scenario: Unmapped envelope named
- **WHEN** the server answers a push with 400 and a push result listing unmapped envelope "Food"
- **THEN** the card shows "Unmapped envelopes: Food" with a link to YNAB Settings

#### Scenario: Uncertain push refused
- **WHEN** the server answers a push with 400 and a push result whose `operationStatus` is `unknown`
- **THEN** the client toasts its `error` as a warning and the card shows it

### Requirement: A failed send is rebuilt on retry
When no payment of the receipt is in YNAB and every saved request is `failed`, a retry SHALL build each request from the current receipt and mappings, with the envelope and account checks, and SHALL save it in place of the old one before sending, keeping the import ID and memo reference. Otherwise a `failed` payment SHALL re-send its saved request, so it still complements the category amounts already sent.

#### Scenario: Category fixed after a rejection
- **WHEN** YNAB rejected a send because its category was deleted, the envelope is relinked to a live category, and the receipt is pushed again
- **THEN** the push sends a request with the new category and the same memo reference, and the record becomes `synced`

#### Scenario: Mapping still missing
- **WHEN** a payment's record is `failed` and its envelope is no longer mapped
- **THEN** the push returns 400 listing the unmapped envelope, and nothing is sent

#### Scenario: Another payment already in YNAB
- **WHEN** a receipt has two payments, the first is `synced` and the second is `failed`, and the receipt is pushed again
- **THEN** the push re-sends the second payment's saved request unchanged

### Requirement: A failed chunk stops a bulk action
When one request of a chunked bulk push or bulk memo sync fails, the client SHALL send no further chunks and SHALL report the failure, naming how many receipts were processed before it.

#### Scenario: Second chunk fails
- **WHEN** a bulk push of 250 receipts gets a network error on its second request
- **THEN** no third request is sent and the error says 100 of 250 receipts were processed

### Requirement: Not in YNAB looks the earlier send up first
Before marking a payment with a saved request as not in YNAB, the action SHALL look the earlier send up by its saved reference in its saved account, as a retry does. It SHALL refuse when YNAB holds it, and when YNAB cannot be checked ("YNAB could not be checked for the earlier send. Try again."), leaving the record `unknown`.

#### Scenario: YNAB unreachable
- **WHEN** a person marks an `unknown` payment as not in YNAB while YNAB cannot be reached
- **THEN** the answer is `resolved` false with "YNAB could not be checked for the earlier send. Try again."

### Requirement: Payments needing review
`GET /api/ynab/receipts/{receiptId}/push-reviews` SHALL return 200 with `data`: one item per payment whose push record in the selected budget is `unknown`, with `localTransactionId`, `date`, `amount` in milliunits, `ynabAccountId`, `error` and `candidates`. Candidates SHALL be non-deleted YNAB transactions in that account with that amount, dated within 3 days, not bound to another payment. When YNAB cannot be read, `candidates` SHALL be null.

#### Scenario: Lost response
- **WHEN** a payment of -12000 milliunits is `unknown` and YNAB holds one unbound transaction of -12000 in its account on the same day
- **THEN** the read lists the payment with that transaction as its only candidate

### Requirement: Settling a push that needs review
`POST /api/ynab/push-reviews/{localTransactionId}/in-ynab` with `ynabTransactionId` SHALL make the payment's `unknown` push record `synced` with that ID when YNAB holds it and the binding checks pass. `POST .../not-in-ynab` SHALL make it `failed` with "Marked as not in YNAB.", so the next push rebuilds it after its lookup; a record with no saved request SHALL be removed instead. Both SHALL answer 200 with `resolved` and, when refused, an `error`.

#### Scenario: Bound by hand
- **WHEN** a person marks an `unknown` payment as in YNAB with a matching transaction ID
- **THEN** the record becomes `synced` with that ID and the receipt no longer needs review

#### Scenario: Earlier send still in YNAB
- **WHEN** a person marks an `unknown` payment as not in YNAB and YNAB holds a transaction with its saved reference
- **THEN** the answer is `resolved` false with "YNAB holds this payment's earlier send (transaction {id}). Use It's in YNAB instead.", and the record stays `unknown`

#### Scenario: Record from before tracking
- **WHEN** a person marks an `unknown` payment with no saved request as not in YNAB
- **THEN** its push record is removed, and the next push starts a new one

#### Scenario: Not settled twice
- **WHEN** the payment's push record is not `unknown`
- **THEN** both actions answer `resolved` false with "This payment has no YNAB push waiting for review."

### Requirement: Binding checks
Binding a payment to a YNAB transaction by hand SHALL be refused, with no override, when the transaction is in another account than the payment's saved request ("The YNAB transaction is in a different account."), has another amount ("The YNAB transaction's amount does not match the payment."), or is bound to another payment's push or memo record in the budget ("The YNAB transaction is already bound to another payment.").

#### Scenario: Wrong amount
- **WHEN** a person marks a -12000 payment as in YNAB with a transaction of -40000
- **THEN** the answer is `resolved` false with "The YNAB transaction's amount does not match the payment.", and the record stays `unknown`

### Requirement: Review actions in the client
When payments need review, the receipt detail "Transaction sync" section SHALL list each with its date, amount and error. It SHALL offer "It's in YNAB" for each candidate and for a YNAB transaction ID typed in, and "Not in YNAB" after a confirmation saying the next push may create a new transaction. A refusal SHALL show its `error`; a success SHALL re-read the statuses.

#### Scenario: No candidates
- **WHEN** a payment needs review and YNAB has no matching transaction
- **THEN** the section says "No matching YNAB transaction found." and still offers the typed ID and "Not in YNAB"
