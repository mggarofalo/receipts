## MODIFIED Requirements

### Requirement: The first send's request is kept and reused
Before a payment's first send, its push record for the selected budget SHALL exist in status `pending`. Every retry of a `pending` or `unknown` payment SHALL re-send or look up the original request, not one recomputed from the current receipt, even after the receipt, envelopes or mappings change. When every payment is already in YNAB or has a saved request it keeps, the push SHALL skip the envelope and account checks.

#### Scenario: Receipt edited after a failed send
- **WHEN** a send timed out (`unknown`), the payment is then edited from $20.00 to $22.00, and the receipt is pushed again
- **THEN** the push looks up the saved -20000 request by its memo reference and sends nothing new

#### Scenario: Record from before tracking
- **WHEN** a payment has an unsynced push record with no saved request
- **THEN** the record is marked `unknown`, nothing is sent, and the push returns 400 with `error` "This YNAB attempt predates immutable operation tracking and cannot be retried automatically. Review the destination transaction before resolving it."

### Requirement: An uncertain send is never sent again
When a retry does not find the earlier send, a `failed` record SHALL send its rebuilt request (see "A failed send is rebuilt on retry"). An `unknown` record, or a `pending` record whose send had started, SHALL NOT be sent. It SHALL stay `unknown` with an error saying the earlier send could not be found by its saved reference.

#### Scenario: Reference edited away
- **WHEN** an `unknown` record's memo reference was removed in YNAB and the receipt is pushed again
- **THEN** nothing is sent, the record stays `unknown`, and the push returns 400 with `operationStatus` `unknown`

## ADDED Requirements

### Requirement: A failed send is rebuilt on retry
A retry of a `failed` payment SHALL build its request from the current receipt, envelope mappings and account mappings, with the envelope and account checks, and SHALL save it in place of the old request before sending. The rebuilt request SHALL keep the record's import ID and memo reference.

#### Scenario: Category fixed after a rejection
- **WHEN** YNAB rejected a send because its category was deleted, the envelope is relinked to a live category, and the receipt is pushed again
- **THEN** the push sends a request with the new category and the same memo reference, and the record becomes `synced`

#### Scenario: Mapping still missing
- **WHEN** a payment's record is `failed` and its envelope is no longer mapped
- **THEN** the push returns 400 listing the unmapped envelope, and nothing is sent
