# ynab-memo-sync Specification

## Purpose

Defines memo sync: matching a receipt's payments to transactions already in YNAB, such as bank imports, and adding a receipt link to their memos. It covers `POST /api/ynab/sync-memos`, `POST /api/ynab/sync-memos/bulk` and `POST /api/ynab/sync-memos/resolve`, the memo sync records they keep, and the client parts that run them. It never creates YNAB transactions (`ynab-transaction-push`), and it does not cover the token, budget selection or account mappings (`ynab-connection`).

## Requirements

### Requirement: Access and configuration
The three memo sync endpoints SHALL accept any authenticated caller, by JWT or API key, in any role. They SHALL return a bodiless 503, without calling YNAB, when no YNAB token is configured. They SHALL also return a bodiless 503 when YNAB rejects the token on a call the service does not handle itself.

#### Scenario: No token
- **WHEN** `YNAB_PAT` is not set and a caller sends `POST /api/ynab/sync-memos`
- **THEN** the server returns 503 with no body

### Requirement: Memo sync request validation
Sync SHALL need a non-empty `receiptId`. Bulk sync SHALL need 1 to 100 `receiptIds`, none empty. Resolve SHALL need a non-empty `localTransactionId` and a non-empty `ynabTransactionId` of at most 256 characters. A body that fails these checks SHALL return 400 with a validation problem document whose `detail` joins the messages.

#### Scenario: Too many receipts
- **WHEN** a caller bulk-syncs 101 receipts
- **THEN** the server returns 400 with `detail` "Cannot sync more than 100 receipts at once."

#### Scenario: Overlong YNAB ID
- **WHEN** a caller resolves with a `ynabTransactionId` of 257 characters
- **THEN** the server returns 400 with `detail` "YNAB transaction ID must not exceed 256 characters."

### Requirement: Results per payment
Sync and bulk sync SHALL return 200 with `results`, one entry per payment acted on; resolve SHALL return 200 with one entry. An entry SHALL hold `localTransactionId`, `receiptId`, `outcome`, `ynabTransactionId`, `error` and `ambiguousCandidates`. `outcome` SHALL be `synced`, `alreadySynced`, `noMatch`, `ambiguous`, `currencySkipped`, `reconciledSkipped` or `failed`. Problems with a request or receipt SHALL be entries, not error statuses.

#### Scenario: Receipt with no payments
- **WHEN** a caller syncs a receipt that has no payments
- **THEN** the server returns 200 with an empty `results` list

### Requirement: Budget and receipt guards
Each operation SHALL read the selected budget and its account mappings once and use them throughout. Repeated receipt IDs, and payments reached twice, SHALL be processed once. A missing budget or a missing receipt SHALL give one `failed` entry per distinct receipt affected, with `localTransactionId` all zeros.

#### Scenario: No budget
- **WHEN** no budget is selected and a caller syncs 2 receipts
- **THEN** each receipt gets one `failed` entry with `error` "No YNAB budget selected."

#### Scenario: Missing receipt in a bulk sync
- **WHEN** a bulk sync names receipt A, which exists, and receipt B, which does not or is in the trash
- **THEN** A's payments get their own entries, and B gets one `failed` entry with "Receipt not found."

### Requirement: Payments that are skipped
A payment not in USD SHALL get `currencySkipped`. A payment whose memo record for the selected budget is `synced` SHALL get `alreadySynced` with its bound YNAB ID. It SHALL need no account mapping and SHALL cause no YNAB write. Records for another budget SHALL NOT count.

#### Scenario: Other currency
- **WHEN** a payment is in CAD
- **THEN** it gets `currencySkipped` with `error` "Non-USD currency: CAD"

#### Scenario: Already linked
- **WHEN** a payment's memo record is `synced` and its account mapping has since been removed
- **THEN** a sync returns `alreadySynced` for it and writes nothing to YNAB

#### Scenario: Linked in another budget
- **WHEN** a payment's memo record is `synced` only for budget A and budget B is selected
- **THEN** the payment is matched again in budget B

### Requirement: Account identity
A payment's account SHALL come from its card's account. Exactly one account mapping in the selected budget, with a non-blank YNAB account ID, SHALL connect that account to YNAB. Otherwise the payment SHALL get `failed` with "Map this payment's account to exactly one account in the selected YNAB budget before syncing." Cards that share an account SHALL share its mapping.

#### Scenario: Payment without a card
- **WHEN** a payment has no card
- **THEN** it gets `failed` with the account-mapping message, and nothing is written to YNAB

### Requirement: Finding candidates
The service SHALL fetch the budget's YNAB transactions once per distinct payment date (a bulk sync once, from the earliest date), ignoring deleted ones. A candidate SHALL be in the mapped YNAB account, on the payment date, with the payment amount in milliunits with its sign reversed. No candidate SHALL give `noMatch`. When a fetch fails, its payments SHALL get `failed` with "Failed to fetch YNAB transactions: {reason}", and the rest SHALL continue.

#### Scenario: Sign reversed
- **WHEN** a $42.17 payment is synced and YNAB holds a -42170 transaction on that date in the mapped account
- **THEN** that transaction is a candidate

#### Scenario: Positive YNAB amount
- **WHEN** YNAB holds only a +42170 transaction on that date
- **THEN** the payment gets `noMatch`

### Requirement: Reconciled transactions are left alone
Reconciled YNAB transactions SHALL never be chosen or written, whether matched automatically or chosen by hand. When every candidate is reconciled, the payment SHALL get `reconciledSkipped` with "All matching YNAB transactions are reconciled."

#### Scenario: Mixed candidates
- **WHEN** a payment has one reconciled and one cleared candidate, and the cleared one's payee matches
- **THEN** the cleared candidate gets the receipt link and the reconciled one is untouched

### Requirement: Payee identity for an automatic match
A candidate SHALL be chosen automatically only when exactly one non-reconciled candidate's payee matches the receipt location. Trimmed and upper-cased, they match when equal, when one contains the other, or when their trigram similarity is at least 0.3. A blank location or payee SHALL never match. Otherwise the payment SHALL get `ambiguous` with the matching candidates, or all non-reconciled ones when none matches.

#### Scenario: Sole candidate with a different payee
- **WHEN** the only candidate's payee is "ACH TRANSFER 0042" and the receipt location is "Costco"
- **THEN** the payment gets `ambiguous` with that one candidate in `ambiguousCandidates`, and no memo is written

#### Scenario: Bank-style payee
- **WHEN** the receipt location is "Costco" and the only candidate's payee is "COSTCO WHSE #1234"
- **THEN** the candidate is chosen automatically

#### Scenario: Candidate fields
- **WHEN** a payment gets `ambiguous`
- **THEN** each candidate carries `id`, `date`, `amount`, `memo`, `payeeName` and `accountId`

### Requirement: One YNAB transaction per payment
Before choosing targets, an operation SHALL reserve every fetched YNAB transaction bound to any payment's memo or push record in the selected budget, whatever its status, as well as those bound to participating payments. It SHALL plan every automatic choice before the first write. A payment SHALL NOT be moved automatically from one YNAB transaction to another.

#### Scenario: Two equal payments
- **WHEN** two payments on one receipt have the same date and amount and both match one YNAB transaction
- **THEN** both get `ambiguous` with "Multiple local payments match this YNAB transaction. Confirm the intended payment." whatever their order

#### Scenario: Owned by another payment
- **WHEN** the chosen transaction is bound to another payment, in this request or not
- **THEN** the payment gets `ambiguous` with "This YNAB transaction is already bound to another participating local payment."

#### Scenario: Bound elsewhere
- **WHEN** a payment is bound to YNAB transaction X and its only match is Y
- **THEN** it gets `failed` with "This payment is already bound to another YNAB transaction. Resolve that binding before syncing."

#### Scenario: Pushed payment
- **WHEN** a payment's push record is `synced` to X and X is its only matching candidate
- **THEN** the sync adds the receipt link to X's memo

#### Scenario: Equal payments in different bulk requests
- **WHEN** a bulk sync sends two equal payments in different requests and YNAB holds one matching transaction
- **THEN** the first request binds it, and the second request's payment gets `ambiguous` instead of being bound to it too

### Requirement: The memo written
The receipt link SHALL be "Receipt: /receipts/{receiptId}". A blank memo SHALL become the link; otherwise the link SHALL follow " | ". The memo SHALL be at most 200 characters, cutting the existing text to make room. A leading "[Receipts push:...]" reference SHALL stay whole at the start. A memo that already contains "/receipts/{receiptId}" SHALL NOT be written.

#### Scenario: Existing bank memo
- **WHEN** the chosen transaction's memo is "Weekly shop"
- **THEN** its memo becomes "Weekly shop | Receipt: /receipts/{receiptId}"

#### Scenario: Pushed memo
- **WHEN** the memo is "[Receipts push:YNAB0b7e5a123c4d4e5f8a9b0c1d2e3f4a5b] Receipt: Costco (2026-03-14)"
- **THEN** the new memo starts with the same complete reference and ends with "Receipt: /receipts/{receiptId}"

### Requirement: Writes are claimed and read fresh
Each payment SHALL keep one memo record per selected budget. Only one attempt at a time SHALL write a payment's memo, and it SHALL read the YNAB transaction again before writing. A memo that already holds the link SHALL be recorded `synced` and reported `alreadySynced`. A successful write SHALL be recorded and reported `synced`.

#### Scenario: Link already there
- **WHEN** the chosen transaction's memo already contains the receipt link and the memo record is `failed`
- **THEN** the record becomes `synced` with that YNAB ID and no error, and no memo is written

#### Scenario: Claim held
- **WHEN** another attempt is already writing the payment's memo
- **THEN** the payment gets `failed` with "Another memo sync for this payment is in progress. Try again shortly." and nothing is written

### Requirement: Failed memo writes
A failed read, or a definite rejection of the write, SHALL be recorded `failed`, bound to the target, and reported `failed`. An uncertain write failure, including a write blocked by an open circuit, SHALL be recorded `unknown`, bound to the target, and reported `failed` with "YNAB may have applied the memo: {reason}. Sync again to confirm." Definite and uncertain failures are defined in `ynab-connection`. A bound memo record SHALL keep the payment out of every push (see `ynab-transaction-push`).

#### Scenario: YNAB times out
- **WHEN** the memo write times out
- **THEN** the record becomes `unknown` and stays bound, and the next sync reads the memo to settle it

#### Scenario: YNAB rejects the write
- **WHEN** YNAB answers 400 to the memo write
- **THEN** the record becomes `failed`, bound to the target

### Requirement: Target missing under the claim
When the target is not there on the fresh read, the record SHALL become `failed` without gaining a binding. The error SHALL be "YNAB transaction not found." when YNAB proves the transaction gone. Otherwise it SHALL be "YNAB transaction not found, and YNAB did not confirm the budget exists. The payment keeps its YNAB link."

#### Scenario: Deleted between fetch and write
- **WHEN** the chosen transaction is deleted in YNAB after the date fetch
- **THEN** the payment gets `failed` with "YNAB transaction not found." and keeps any earlier binding

### Requirement: Dropping a binding to a deleted transaction
Before matching, a sync SHALL look up by ID each bound YNAB transaction missing from that date's fetch. Only proof of deletion SHALL drop the binding: YNAB serving it flagged deleted, or answering 404 for it while answering for the budget. The record SHALL then become `failed` with "YNAB transaction not found." and no binding, and the payment SHALL be matched afresh. Anything else SHALL keep the binding.

#### Scenario: Re-imported under a new ID
- **WHEN** a payment's bound YNAB transaction was deleted and YNAB re-imported it under a new ID
- **THEN** the sync drops the old binding and binds the payment to the new transaction

#### Scenario: Moved to another date
- **WHEN** the bound transaction's date was changed in YNAB
- **THEN** the lookup finds it, and the binding is kept

### Requirement: Resolving a match by hand
`POST /api/ynab/sync-memos/resolve` SHALL bind a payment to the chosen YNAB transaction and write the receipt link, with the outcomes above, once the choice passes the checks in "Resolve checks the chosen transaction". It SHALL NOT check the chosen transaction's date or payee, and it SHALL replace the payment's memo binding. Other YNAB failures during its first lookup SHALL return 500.

#### Scenario: Choose a candidate
- **WHEN** the user resolves an `ambiguous` payment to candidate "remote-1", which is not reconciled, is in the mapped account and has the payment's amount
- **THEN** the memo of "remote-1" gets the receipt link, and the result is `synced` with `ynabTransactionId` "remote-1"

#### Scenario: Missing payment
- **WHEN** the `localTransactionId` does not exist
- **THEN** the result is `failed` with "Local transaction not found."

#### Scenario: Reconciled choice
- **WHEN** the chosen transaction is reconciled
- **THEN** the result is `reconciledSkipped` with "YNAB transaction is reconciled." and nothing is written

### Requirement: Resolving against a deleted transaction
When YNAB proves the chosen transaction gone and the payment's memo record is bound to it, resolve SHALL re-run matching for that payment alone, with the receipt's other payments reserved, and return that result. When the record is not bound to it, resolve SHALL return `failed` with "YNAB transaction not found."

#### Scenario: Bound transaction deleted
- **WHEN** a payment bound to X is resolved to X after X was deleted and re-imported as Y
- **THEN** the payment is re-matched and bound to Y

### Requirement: Bulk memo sync
Bulk sync SHALL run as one operation: one budget, one set of reservations, one YNAB fetch from the earliest payment date that needs YNAB. A receipt whose payments are all already synced or not in USD SHALL be answered without any YNAB call. Each YNAB call SHALL be made only as the rate-limit budget allows (see "Bulk memo sync admits what the budget covers"). Single sync and resolve SHALL NOT be checked. Memo writes SHALL never be retried automatically (see `ynab-connection`).

#### Scenario: Quota too low
- **WHEN** 4 requests remain and a caller bulk-syncs 10 receipts that each have one matching payment
- **THEN** the server returns 200, fetches once, writes 3 memos, and returns a `failed` rate-limit entry for each of the other 7 payments without writing them

#### Scenario: Already-synced receipts
- **WHEN** a caller bulk-syncs 300 receipts whose payments are all already synced
- **THEN** every payment is reported `alreadySynced` and the server makes no YNAB call

#### Scenario: No automatic retry
- **WHEN** a memo write fails with a 503
- **THEN** the write is not retried, and the record becomes `unknown`

### Requirement: Memo sync on the receipt page
The receipt page's YNAB card SHALL have a "Memo sync" section with a "Sync Memos" button. After a sync it SHALL show badges for synced, already synced, no match, ambiguous, reconciled and failed counts, and one row per payment with its outcome and error. An `ambiguous` row SHALL offer "Resolve". The button SHALL be disabled while YNAB is unavailable, while a sync or resolve runs, and while the resolve dialog is open.

#### Scenario: Ambiguous result
- **WHEN** a sync returns one `ambiguous` payment with two candidates
- **THEN** the page shows an "Ambiguous" row with a "Resolve" button

#### Scenario: No payments
- **WHEN** a sync returns no results
- **THEN** the section says "No transactions found for this receipt."

#### Scenario: Request fails
- **WHEN** the sync request fails without a problem `detail`
- **THEN** the section shows "Failed to sync memos to YNAB. Please try again."

### Requirement: Resolve dialog
"Resolve" SHALL open the "Resolve Ambiguous Match" dialog listing candidates with date, payee, amount and memo, each with "Select". Selecting SHALL call resolve. On `synced` or `alreadySynced` the dialog SHALL close and the receipt SHALL be synced again. Any other result SHALL keep the dialog open showing the result's `error`. The dialog SHALL NOT close while a resolve runs.

#### Scenario: Reconciled choice
- **WHEN** the user selects a candidate that became reconciled
- **THEN** the dialog stays open and shows "YNAB transaction is reconciled."

### Requirement: Memo sync toasts and bulk memo sync
After a sync or bulk sync, the client SHALL toast the synced and failed counts, or "No transactions were synced" when there are neither. The YNAB settings page's "Bulk YNAB Sync" card SHALL offer "Sync All Memos", which sends every receipt ID in requests of at most 100, one after another, shows progress, and shows count badges for the combined results, including currency skipped. A failed request SHALL show "Failed to sync memos to YNAB. Please try again."

#### Scenario: Some failed
- **WHEN** a sync returns 2 `synced` and 1 `failed`
- **THEN** the client shows the warning "Synced 2 transaction memo(s) to YNAB; 1 failed"

#### Scenario: All failed
- **WHEN** a sync returns 3 `failed`
- **THEN** the client shows the error "Failed to sync 3 transaction memo(s) to YNAB"

#### Scenario: More than 100 receipts
- **WHEN** the user presses "Sync All Memos" with 150 receipts
- **THEN** the client sends requests of 100 and 50 IDs in turn and the badges count the results of both

### Requirement: Bulk memo sync admits what the budget covers
Bulk sync SHALL check the local rate-limit budget before each YNAB call: the fetch, each lookup of a bound transaction missing from it, and each memo write. A payment whose write is not covered SHALL get one `failed` entry with an `error` starting "YNAB API rate limit would be exceeded." and no write, and SHALL stay reserved. A skipped lookup SHALL keep the binding. A payment that matches nothing SHALL cost no call beyond the fetch.

#### Scenario: Budget covers some
- **WHEN** 3 requests remain and a caller bulk-syncs 5 receipts that each have one matching payment
- **THEN** the server fetches once, writes 2 memos, and the other 3 payments each get a `failed` rate-limit entry

#### Scenario: Unmatched receipts do not block later ones
- **WHEN** 2 requests remain and a caller bulk-syncs a receipt that matches nothing followed by one that matches
- **THEN** the first gets `noMatch` and the second's memo is written

### Requirement: Resolve checks the chosen transaction
Resolve SHALL answer `failed`, before calling YNAB, for a payment whose account does not map to exactly one account in the selected budget. It SHALL refuse with `failed` and a reason a chosen transaction in a different YNAB account from the mapped one, with a different amount, or bound by a push or memo record to another payment. A refused resolve SHALL write nothing. There SHALL be no override.

#### Scenario: Different account
- **WHEN** the chosen transaction is in a YNAB account other than the one the payment's account maps to
- **THEN** the result is `failed` with "The YNAB transaction is in a different account." and nothing is written

#### Scenario: Different amount
- **WHEN** a $40.00 payment is resolved to a YNAB transaction of $12.00
- **THEN** the result is `failed` with "The YNAB transaction's amount does not match the payment." and nothing is written

#### Scenario: Bound to another payment
- **WHEN** payment A is bound to YNAB transaction T and payment B is resolved to T
- **THEN** the result is `failed` with "The YNAB transaction is already bound to another payment.", B stays unbound, and B's next push is not skipped

#### Scenario: Unmapped account
- **WHEN** the payment's account maps to no account in the selected budget
- **THEN** the result is `failed` and nothing is written
