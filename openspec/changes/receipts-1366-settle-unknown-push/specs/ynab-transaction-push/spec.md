## MODIFIED Requirements

### Requirement: An uncertain send is never sent again
When a retry does not find the earlier send, a `failed` record SHALL send its rebuilt request (see "A failed send is rebuilt on retry"). An `unknown` record, or a `pending` record whose send had started, SHALL NOT be sent. It SHALL stay `unknown` with an error saying the earlier send could not be found by its saved reference, until a person settles it (see "Settling a push that needs review").

#### Scenario: Reference edited away
- **WHEN** an `unknown` record's memo reference was removed in YNAB and the receipt is pushed again
- **THEN** nothing is sent, the record stays `unknown`, and the push returns 400 with `operationStatus` `unknown`

### Requirement: Sync status in lists and polling
The receipts list and receipt detail SHALL show a YNAB chip per receipt: synced, pending, error (for `failed` or `unknown`) or none. When statuses cannot be read, the chip SHALL show unavailable, titled "Last known: {label}" if one was read. Statuses SHALL be fresh for 30 seconds. While any shown receipt is `pending`, the client SHALL re-read every 10 seconds. It SHALL also re-read after push, memo and review actions and on sync record or sync event changes.

#### Scenario: Pending settles
- **WHEN** a receipt shows pending
- **THEN** the client re-reads its status every 10 seconds until it is no longer `pending`

#### Scenario: Unknown waits for a person
- **WHEN** the only shown receipt is `unknown`
- **THEN** the client does not re-read its status on a timer

## ADDED Requirements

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
