## MODIFIED Requirements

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

### Requirement: Finding candidates
The service SHALL fetch the budget's YNAB transactions once per distinct payment date (a bulk sync once, from the earliest date), ignoring deleted ones. A candidate SHALL be in the mapped YNAB account, on the payment date, with the payment amount in milliunits with its sign reversed. No candidate SHALL give `noMatch`. When a fetch fails, its payments SHALL get `failed` with "Failed to fetch YNAB transactions: {reason}", and the rest SHALL continue.

#### Scenario: Sign reversed
- **WHEN** a $42.17 payment is synced and YNAB holds a -42170 transaction on that date in the mapped account
- **THEN** that transaction is a candidate

#### Scenario: Positive YNAB amount
- **WHEN** YNAB holds only a +42170 transaction on that date
- **THEN** the payment gets `noMatch`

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

## ADDED Requirements

### Requirement: Bulk memo sync admits what the budget covers
Bulk sync SHALL check the local rate-limit budget before each YNAB call: the fetch, each lookup of a bound transaction missing from it, and each memo write. A payment whose write is not covered SHALL get one `failed` entry with an `error` starting "YNAB API rate limit would be exceeded." and no write, and SHALL stay reserved. A skipped lookup SHALL keep the binding. A payment that matches nothing SHALL cost no call beyond the fetch.

#### Scenario: Budget covers some
- **WHEN** 3 requests remain and a caller bulk-syncs 5 receipts that each have one matching payment
- **THEN** the server fetches once, writes 2 memos, and the other 3 payments each get a `failed` rate-limit entry

#### Scenario: Unmatched receipts do not block later ones
- **WHEN** 2 requests remain and a caller bulk-syncs a receipt that matches nothing followed by one that matches
- **THEN** the first gets `noMatch` and the second's memo is written
