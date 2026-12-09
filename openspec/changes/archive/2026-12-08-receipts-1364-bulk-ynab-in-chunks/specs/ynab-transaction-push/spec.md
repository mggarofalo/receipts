## MODIFIED Requirements

### Requirement: Bulk push checks the rate limit first
Before each receipt in a bulk push, the server SHALL check that the local rate-limit budget covers 2 YNAB requests. Once it does not, that receipt and every later one SHALL fail without any YNAB call. The `error` SHALL start "YNAB API rate limit would be exceeded. {remaining}/{max} requests remaining." and add " Try again after {HH:mm:ss} UTC." when the reset time is known. A single push SHALL NOT be checked.

#### Scenario: Quota nearly spent
- **WHEN** 10 of 200 requests remain, a caller bulk-pushes 6 receipts, and each push uses 2 requests
- **THEN** the server returns 200, the first 5 receipts are pushed, and the sixth result has `success` false with an `error` starting "YNAB API rate limit would be exceeded. 0/200 requests remaining."

#### Scenario: Pressing again continues
- **WHEN** a bulk push stopped at the rate limit and the user pushes all receipts again after the window resets
- **THEN** the receipts already pushed cost no YNAB request and the rest are pushed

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

## ADDED Requirements

### Requirement: A failed chunk stops a bulk action
When one request of a chunked bulk push or bulk memo sync fails, the client SHALL send no further chunks and SHALL report the failure, naming how many receipts were processed before it.

#### Scenario: Second chunk fails
- **WHEN** a bulk push of 250 receipts gets a network error on its second request
- **THEN** no third request is sent and the error says 100 of 250 receipts were processed
