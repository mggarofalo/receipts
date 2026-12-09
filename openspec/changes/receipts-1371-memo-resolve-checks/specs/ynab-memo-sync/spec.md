## MODIFIED Requirements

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

## ADDED Requirements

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
