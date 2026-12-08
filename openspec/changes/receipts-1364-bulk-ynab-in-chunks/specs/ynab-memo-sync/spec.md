## MODIFIED Requirements

### Requirement: Bulk memo sync
Bulk sync SHALL run as one operation: one budget, one set of reservations, one fetch per date. A receipt whose payments are all already synced or not in USD SHALL be answered without any YNAB call. The other receipts SHALL be admitted only as the rate-limit budget allows (see "Bulk memo sync admits what the budget covers"). Single sync and resolve SHALL NOT be checked. Memo writes SHALL never be retried automatically (see `ynab-connection`).

#### Scenario: Quota too low
- **WHEN** 20 requests remain and a caller bulk-syncs 10 receipts that are not yet synced
- **THEN** the server returns 200, syncs the first 6 receipts, and returns a `failed` rate-limit entry for each of the other 4 without calling YNAB for them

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

## ADDED Requirements

### Requirement: Bulk memo sync admits what the budget covers
For each receipt that needs YNAB, bulk sync SHALL estimate 3 YNAB requests and admit receipts in request order while the local rate-limit budget covers them all. Each receipt not admitted SHALL get one `failed` entry, with an `error` starting "YNAB API rate limit would be exceeded.", and no YNAB call.

#### Scenario: Budget covers some
- **WHEN** 9 requests remain and a caller bulk-syncs 5 receipts that are not yet synced
- **THEN** the first 3 are synced and the last 2 each get a `failed` rate-limit entry
