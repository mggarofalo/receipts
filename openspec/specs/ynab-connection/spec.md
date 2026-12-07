# ynab-connection Specification

## Purpose

Defines how Receipts connects to YNAB and maps its own accounts to YNAB accounts. It covers the personal access token, connection and health status, the YNAB API rate limit, budget selection, reading YNAB budgets, accounts and categories, account mappings and previous-budget ("stale") mappings. It also covers the connection, budget and account-mapping parts of the `/ynab` and `/settings/ynab` pages. Pushing transactions, receipt sync statuses and the sync-event feed belong to `ynab-transaction-push`. Memo sync belongs to `ynab-memo-sync`. Envelope-to-YNAB-category links (`/api/ynab/envelope-mappings`) belong to `envelope-catalog`.

## Requirements

### Requirement: Who may use the connection endpoints
Every endpoint in this capability SHALL require an authenticated caller, by JWT or by API key, and an unauthenticated request SHALL return 401. Selecting the budget and deleting previous-budget mappings SHALL also require the `Admin` role; a signed-in caller without it SHALL receive 403 with no body. Every other endpoint here SHALL allow any role, including `User`.

#### Scenario: Non-admin selects a budget
- **WHEN** a signed-in user with only the `User` role sends `PUT /api/ynab/settings/budget` with a valid budget ID
- **THEN** the server returns 403 with no body and the selection does not change

#### Scenario: Non-admin API key deletes previous-budget mappings
- **WHEN** an API key whose user has only the `User` role sends `DELETE /api/ynab/stale-mappings`
- **THEN** the server returns 403 with no body and no mapping is deleted

#### Scenario: Non-admin reads mappings
- **WHEN** a signed-in user with only the `User` role sends `GET /api/ynab/account-mappings`
- **THEN** the server returns 200

#### Scenario: Anonymous caller
- **WHEN** a request to `GET /api/ynab/account-mappings` carries no credentials
- **THEN** the server returns 401

### Requirement: One personal access token configures YNAB
YNAB SHALL count as configured exactly when the `YNAB_PAT` setting holds a non-blank value. The token SHALL be sent to YNAB as a Bearer token. Receipts SHALL support one token at a time. The YNAB base URL SHALL be `https://api.ynab.com/v1`. The cache lifetimes (300 seconds) and the local rate-limit budget (200 requests per 3,600 seconds) SHALL be fixed values that configuration cannot change.

#### Scenario: Blank token
- **WHEN** `YNAB_PAT` is set to whitespace only
- **THEN** YNAB is reported as not configured

#### Scenario: Token present
- **WHEN** `YNAB_PAT` holds a token
- **THEN** YNAB is reported as configured, whether or not the token is valid

### Requirement: Live YNAB reads refuse when YNAB is not configured
When YNAB is not configured, `GET /api/ynab/budgets`, `GET /api/ynab/accounts` and `GET /api/ynab/categories` SHALL return a bodiless 503 without calling YNAB. The connection status, health status, rate-limit status, selected-budget, account-mapping and stale-mapping endpoints SHALL keep working without a token, because they read only local state.

#### Scenario: Budgets without a token
- **WHEN** `YNAB_PAT` is not set and a caller sends `GET /api/ynab/budgets`
- **THEN** the server returns 503 with no body

#### Scenario: Mappings without a token
- **WHEN** `YNAB_PAT` is not set and a caller sends `GET /api/ynab/account-mappings`
- **THEN** the server returns 200 with the stored mappings for the selected budget

### Requirement: YNAB failures on live reads
When YNAB answers 401 to `GET /api/ynab/budgets`, `GET /api/ynab/accounts` or `GET /api/ynab/categories`, the server SHALL return a bodiless 503. Any other YNAB failure on these reads (a 404, a 429 after retries, a 5xx, a network error or an open circuit) SHALL return 500 with a problem document that carries an `errorId` and a `correlationId` and no YNAB detail.

#### Scenario: Revoked token
- **WHEN** the configured token has been revoked and a caller sends `GET /api/ynab/accounts`
- **THEN** the server returns 503 with no body

#### Scenario: YNAB outage
- **WHEN** YNAB keeps answering 500 and a caller sends `GET /api/ynab/budgets`
- **THEN** the server returns 500 with a problem document containing `errorId` and `correlationId`

### Requirement: Connection status
`GET /api/ynab/connection-status` SHALL return 200 with `isConfigured`, `isConnected` and `lastSuccessfulSyncUtc`. Without a token it SHALL report false, false and null without calling YNAB. With a token it SHALL list budgets, and `isConnected` SHALL say whether that worked; a failure SHALL NOT fail the request. `lastSuccessfulSyncUtc` SHALL be the latest sync time in the selected budget, or null.

#### Scenario: Not configured
- **WHEN** `YNAB_PAT` is not set
- **THEN** the response is `{ isConfigured: false, isConnected: false, lastSuccessfulSyncUtc: null }`

#### Scenario: Token rejected
- **WHEN** a token is set but YNAB answers 401
- **THEN** the server returns 200 with `isConfigured` true and `isConnected` false

#### Scenario: Another budget's syncs
- **WHEN** budget A has synced records, budget B is selected and has none
- **THEN** `lastSuccessfulSyncUtc` is null

### Requirement: Connection checks are logged only when they reach YNAB
A connection-status request SHALL append a `Validate` sync event, with its success, HTTP status, error message and YNAB request ID, only when it made a live call to YNAB. A check answered from the budget cache SHALL record nothing. A failure to write the event SHALL NOT fail the status request.

#### Scenario: Cached check
- **WHEN** the budget list was fetched 2 minutes ago and a caller sends `GET /api/ynab/connection-status`
- **THEN** the response reports connected and no `Validate` event is written

#### Scenario: Failed check
- **WHEN** a connection check to YNAB fails
- **THEN** a `Validate` event with success false and the error message is written

### Requirement: Health snapshot
`GET /api/ynab/status` SHALL return 200 with `isConfigured`, `lastValidatedAt`, `lastPushSuccessAt`, `lastPushFailureAt`, `pushCountLast24h`, `pushCountLast7d`, `pushCountLast30d`, `pushSuccessLast30d` and `pushFailureLast30d`. It SHALL derive these from the sync-event log and SHALL NOT call YNAB. `lastValidatedAt` SHALL be the latest successful `Validate` event. `pushFailureLast30d` SHALL be the 30-day count minus the 30-day successes, never below 0.

#### Scenario: Recent pushes
- **WHEN** the log holds 3 push events in the last 24 hours (2 succeeded) and 1 failed push 10 days ago
- **THEN** the counts are 3 for 24h, 3 for 7d, 4 for 30d, 2 successes and 2 failures for 30d

#### Scenario: Nothing logged
- **WHEN** the event log is empty
- **THEN** all counts are 0 and all timestamps are null

### Requirement: Reading YNAB budgets, accounts and categories
`GET /api/ynab/budgets` SHALL return every budget of the token as `id` and `name`. `GET /api/ynab/accounts` SHALL return the selected budget's accounts that are neither deleted nor closed, with `id`, `name`, `type`, `onBudget`, `closed` and `balance`. `GET /api/ynab/categories` SHALL return the selected budget's visible categories with `id`, `name`, `categoryGroupId`, `categoryGroupName` and `hidden`.

#### Scenario: Closed account hidden
- **WHEN** the selected budget has an open "Checking" and a closed "Old Savings"
- **THEN** `GET /api/ynab/accounts` returns only "Checking"

#### Scenario: System groups hidden
- **WHEN** the selected budget has groups "Bills", "Credit Card Payments" and "Internal Master Category"
- **THEN** `GET /api/ynab/categories` returns only categories from "Bills", matching those group names in any case

#### Scenario: Hidden and deleted categories
- **WHEN** group "Bills" has a hidden category "Old Gym" and a deleted category "Cable"
- **THEN** neither appears in `GET /api/ynab/categories`

### Requirement: Account and category reads need a selected budget
When no budget is selected, `GET /api/ynab/accounts` SHALL return 200 with an empty list and `GET /api/ynab/categories` SHALL return a bodiless 503. Neither SHALL call YNAB in that case.

#### Scenario: Accounts before selection
- **WHEN** YNAB is configured, no budget is selected and a caller sends `GET /api/ynab/accounts`
- **THEN** the server returns 200 with `data: []`

#### Scenario: Categories before selection
- **WHEN** YNAB is configured, no budget is selected and a caller sends `GET /api/ynab/categories`
- **THEN** the server returns 503 with no body

### Requirement: YNAB reads are cached for five minutes
The budget list, and each budget's accounts and categories, SHALL be cached in server memory for 300 seconds. The cache SHALL be keyed by the token's identity and the budget ID, so a rotated token never reads the previous token's cache.

#### Scenario: Repeat within the lifetime
- **WHEN** a caller lists budgets twice within 300 seconds with the same token
- **THEN** YNAB is called once

#### Scenario: Token rotated
- **WHEN** `YNAB_PAT` changes to a new token and a caller lists budgets
- **THEN** the server calls YNAB with the new token instead of reusing the old list

### Requirement: Selecting the budget
`GET /api/ynab/settings/budget` SHALL return 200 with `selectedBudgetId`, or null when none is selected. `PUT /api/ynab/settings/budget` SHALL take a `budgetId` UUID and return 204. A missing, malformed or all-zero UUID SHALL return 400 with a validation problem document. The ID SHALL be stored in lowercase hyphenated form. The server SHALL NOT check that YNAB knows the budget, and SHALL NOT require a configured token. There SHALL be one selection for the whole installation.

#### Scenario: Uppercase spelling
- **WHEN** a caller selects `{ "budgetId": "AB12CD34-0000-4000-8000-00000000BEEF" }`
- **THEN** `GET /api/ynab/settings/budget` returns `ab12cd34-0000-4000-8000-00000000beef`

#### Scenario: Empty UUID
- **WHEN** a caller selects `00000000-0000-0000-0000-000000000000`
- **THEN** the server returns 400 with "Budget ID must not be empty."

### Requirement: Switching budgets is non-destructive
The selected budget SHALL be part of the identity of every account mapping, envelope category link and sync record. Changing the selection SHALL NOT change or delete mappings or sync records of other budgets. Lists, pushes and status projections SHALL then use only the new budget. A selection that matches the stored one SHALL change nothing and send no change notification.

#### Scenario: Switch and switch back
- **WHEN** budget A has 2 account mappings, a caller selects budget B, then selects A again
- **THEN** the 2 mappings for A are listed again, unchanged

#### Scenario: Same budget again
- **WHEN** a caller selects the budget that is already selected
- **THEN** the server returns 204 and no `ynab-budget` change is published

### Requirement: Listing account mappings
`GET /api/ynab/account-mappings` SHALL return 200 with the mappings of the selected budget only, oldest first. Each mapping SHALL carry `id`, `receiptsAccountId`, `ynabAccountId`, `ynabAccountName`, `ynabBudgetId`, `createdAt` and `updatedAt`. With no budget selected, the list SHALL be empty.

#### Scenario: Other budget hidden
- **WHEN** account "Visa" is mapped in budget A and budget B is selected
- **THEN** the list does not include the "Visa" mapping

### Requirement: Creating an account mapping
`POST /api/ynab/account-mappings` SHALL take `receiptsAccountId`, `ynabAccountId`, `ynabAccountName` and `ynabBudgetId`, all required. It SHALL return 400 when a field is empty, the budget is not the selected one, or the Receipts account does not exist. On success it SHALL return 201 with the mapping and a `Location` of `/api/ynab/account-mappings/{id}`. The server SHALL NOT check the YNAB account ID against YNAB.

#### Scenario: Valid mapping
- **WHEN** budget B is selected and a caller maps account "Visa" to YNAB account "Chase Visa" in budget B
- **THEN** the server returns 201 with the new mapping, and it appears in the list

#### Scenario: Wrong budget
- **WHEN** budget B is selected and the request names budget A
- **THEN** the server returns 400 with `detail` "The mapping budget must match the selected YNAB budget."

#### Scenario: Unknown account
- **WHEN** `receiptsAccountId` names no Receipts account
- **THEN** the server returns 400 with `detail` "Account with ID '<id>' does not exist." and no mapping is created

#### Scenario: Empty YNAB account name
- **WHEN** the request has an empty `ynabAccountName`
- **THEN** the server returns 400 with a validation problem document saying "YNAB account name must not be empty."

### Requirement: One mapping per account per budget
A Receipts account SHALL have at most one mapping in each budget. The same Receipts account MAY have mappings in several budgets. Two Receipts accounts MAY map to the same YNAB account. A second create for an account already mapped in the selected budget SHALL be refused by the database and SHALL return 500 with a problem document.

#### Scenario: Second mapping in the same budget
- **WHEN** account "Visa" is already mapped in budget B and a caller creates another mapping for "Visa" in budget B
- **THEN** the server returns 500 and the first mapping is unchanged

#### Scenario: Same account, two budgets
- **WHEN** account "Visa" is mapped in budget A and a caller maps it in budget B
- **THEN** both mappings exist

### Requirement: Changing and removing an account mapping
`PUT /api/ynab/account-mappings/{id}` SHALL change only the YNAB account ID, YNAB account name and `updatedAt`, and SHALL return 400 for an empty field or a budget other than the selected one. `DELETE /api/ynab/account-mappings/{id}` SHALL remove the mapping. Both SHALL return a bodiless 404 when the mapping is missing or belongs to another budget, and 204 on success. A mapping SHALL never move to another budget or Receipts account.

#### Scenario: Point at another YNAB account
- **WHEN** a caller updates a budget-B mapping to YNAB account "Amex"
- **THEN** the server returns 204 and the mapping now names "Amex"

#### Scenario: Mapping from another budget
- **WHEN** budget B is selected and a caller deletes a mapping that belongs to budget A
- **THEN** the server returns 404 with no body and the mapping still exists

#### Scenario: Update naming another budget
- **WHEN** budget B is selected and a caller updates a budget-B mapping with `ynabBudgetId` A
- **THEN** the server returns 400 with `detail` "The mapping budget must match the selected YNAB budget."

### Requirement: Mapping changes notify clients and are not audited
Creating, changing or deleting an account mapping, and clearing stale mappings that removed at least one row, SHALL publish a `ynab-mapping` change. Changing the selected budget SHALL publish a `ynab-budget` change. Account mappings and the budget selection SHALL NOT be written to the audit log.

#### Scenario: Mapping created
- **WHEN** a caller creates an account mapping
- **THEN** connected clients receive a `ynab-mapping` change and no audit entry is written

### Requirement: Previous-budget mappings
`GET /api/ynab/stale-mappings` SHALL return 200 with `staleAccountMappingCount`, `staleCategoryMappingCount` and `currentBudgetId`. The counts SHALL be the account mappings and envelope category links whose budget is not the selected one. `DELETE /api/ynab/stale-mappings` SHALL delete all of those rows and return 200 with `deletedAccountMappings` and `deletedCategoryMappings`. With no budget selected, both SHALL return zero counts and delete nothing.

#### Scenario: After a budget switch
- **WHEN** budget A had 2 account mappings and 3 envelope links and budget B is now selected
- **THEN** `GET` returns counts 2 and 3 with `currentBudgetId` B, and `DELETE` returns 2 and 3 and removes them

#### Scenario: No budget selected
- **WHEN** no budget is selected and a caller sends `DELETE /api/ynab/stale-mappings`
- **THEN** the server returns 200 with both counts 0 and deletes nothing

### Requirement: Rate-limit status
`GET /api/ynab/rate-limit-status` SHALL return 200 with the remaining, maximum and used request counts and the window times. The server SHALL count each completed YNAB call once in a 3,600-second sliding window against 200; automatic retry attempts and calls that end with no response SHALL NOT be counted. A YNAB `X-Rate-Limit: used/limit` header seen within that window SHALL replace the local count and maximum. Remaining SHALL never go below 0. Counts SHALL live in memory and reset on restart.

#### Scenario: Fresh start
- **WHEN** the server has made no YNAB requests
- **THEN** `remainingRequests` is 200, `maxRequests` 200, `requestsUsed` 0, and `windowResetAt` and `oldestRequestAt` null

#### Scenario: Window reset time
- **WHEN** the oldest counted request was at 10:00 UTC
- **THEN** `oldestRequestAt` is 10:00 and `windowResetAt` is 11:00

#### Scenario: Server header wins
- **WHEN** the last YNAB response carried `X-Rate-Limit: 150/200` 10 minutes ago and the server counted 12 requests
- **THEN** the response has 150 used and 50 remaining

### Requirement: Safe retries and the circuit breaker
Reads from YNAB SHALL be retried up to 3 times, with exponential backoff and jitter, on a network error or a 429, 503 or 504 answer, honouring `Retry-After`. POST and PATCH SHALL NOT be retried. A circuit breaker SHALL open for 60 seconds when at least half of at least 5 calls in 30 seconds fail. For the breaker, a failure SHALL be a network error, a 5xx, a 408 or a 429; a 401 or 404 SHALL NOT count.

#### Scenario: Throttled read
- **WHEN** YNAB answers a budget read with 429 and `Retry-After: 2`, then 200
- **THEN** the read succeeds after waiting 2 seconds

#### Scenario: Rejected token does not trip the breaker
- **WHEN** YNAB answers 401 to 6 reads in 30 seconds
- **THEN** none is retried and the circuit stays closed

#### Scenario: Lost transaction create
- **WHEN** a transaction create to YNAB times out
- **THEN** it is not retried automatically

### Requirement: Definite and uncertain YNAB failures
A YNAB failure SHALL count as a definite rejection, proving YNAB did not apply a write, when it is a 401, a 404, another 4xx except 408, or a transaction create blocked by an open circuit. Every other failure SHALL count as uncertain, including a memo update blocked by an open circuit. How pushes and memo sync act on each kind belongs to `ynab-transaction-push` and `ynab-memo-sync`.

#### Scenario: Open circuit on create
- **WHEN** the circuit is open and a transaction create is attempted
- **THEN** the failure is a definite rejection with the message that the transaction was not sent

#### Scenario: Open circuit on a memo update
- **WHEN** the circuit is open and a memo update is attempted
- **THEN** the failure is uncertain

#### Scenario: Gateway timeout
- **WHEN** a YNAB write answers 504
- **THEN** the failure is uncertain

#### Scenario: Not found
- **WHEN** YNAB answers 404
- **THEN** the failure is a definite rejection with the message "YNAB resource not found."

### Requirement: YNAB status page
The `/ynab` page ("YNAB status") SHALL be open to any signed-in user. Without a token it SHALL show only the empty state "YNAB is not configured", linking to `/settings/ynab`. Otherwise it SHALL show Connection and API rate limit cards beside the push parts owned by `ynab-transaction-push`. The rate-limit bar SHALL turn amber at 50 or fewer remaining, and red with a low-quota warning at 20 or fewer. Status data SHALL refresh every 30 seconds.

#### Scenario: Not configured
- **WHEN** a user opens `/ynab` and the connection status reports `isConfigured` false
- **THEN** the page shows "YNAB is not configured" and no cards

#### Scenario: Connection card
- **WHEN** the token works, the last sync was 2 hours ago and the last validation was 5 minutes ago
- **THEN** the Connection card shows Connected, "Last sync 2h ago" and "Validated 5m ago"

#### Scenario: Rate-limit request fails
- **WHEN** `GET /api/ynab/rate-limit-status` fails on `/ynab`
- **THEN** the API rate limit card shows "YNAB rate-limit status is unavailable. Any usage shown is last known." with a retry action

#### Scenario: Low quota
- **WHEN** the rate-limit status reports 15 remaining of 200
- **THEN** the bar is red and the page warns that the API quota is running low

#### Scenario: Quota getting low
- **WHEN** the rate-limit status reports 45 remaining of 200
- **THEN** the bar is amber and no warning is shown

### Requirement: YNAB settings page, connection and budget
The `/settings/ynab` page ("YNAB") SHALL be open to any signed-in user. Its Connection Status card SHALL show Connected, Disconnected or Not Configured. Without a token, the budget and mapping cards SHALL be hidden. The Budget Selection card SHALL list the token's budgets by name and save a choice at once. Its selector SHALL be disabled while budgets or the selection are loading, failing or saving, and always for a user without the `Admin` role.

#### Scenario: Token rejected
- **WHEN** a user opens `/settings/ynab` and the connection status reports configured but not connected
- **THEN** the card shows Disconnected and "YNAB PAT is configured but the connection failed. Check your token."

#### Scenario: Not configured
- **WHEN** a user opens `/settings/ynab` without a token set
- **THEN** the card shows Not Configured with a hint to set `YNAB_PAT`, and no budget or mapping cards appear

#### Scenario: Choosing a budget
- **WHEN** an Admin picks "Household" from the budget selector
- **THEN** the selection is saved and a "YNAB budget selected" toast appears

#### Scenario: Non-admin
- **WHEN** a user without the `Admin` role opens `/settings/ynab` with a budget selected
- **THEN** the selector shows the selected budget and is disabled, with the note "Only an Admin can choose the budget."

### Requirement: YNAB settings page, account mapping
The Account Mapping card SHALL list every Receipts account with a selector of the selected budget's open YNAB accounts plus "Not mapped". Choosing a YNAB account SHALL create or update the mapping; "Not mapped" or Remove SHALL delete it. Mapping reads SHALL start only when the selected budget is among the loaded budgets. Selectors SHALL be disabled while reads are unproven or a change is saving.

#### Scenario: Map an account
- **WHEN** a user picks YNAB account "Chase Visa" for Receipts account "Visa", which has no mapping
- **THEN** a mapping is created in the selected budget and "Account mapping created" appears

#### Scenario: Unmap an account
- **WHEN** a user presses Remove next to a mapped account
- **THEN** the mapping is deleted and "Account mapping removed" appears

#### Scenario: Change the target
- **WHEN** a user picks "Amex" for an account already mapped to "Chase Visa"
- **THEN** the mapping is updated and "Account mapping updated" appears

#### Scenario: No budget selected
- **WHEN** YNAB is configured but no budget is selected
- **THEN** the card says "Select a budget above to map accounts."

#### Scenario: No Receipts accounts
- **WHEN** the selected budget is valid and Receipts has no accounts
- **THEN** the card says "No receipts accounts found. Create accounts first."

### Requirement: YNAB settings page, previous-budget banner
When the selected budget has previous-budget mappings, the settings page SHALL show a banner naming the counts ("N account mapping(s)" and "M envelope link(s)") and saying they are preserved and ignored. For an Admin it SHALL offer "Delete previous-budget mappings"; pressing it SHALL call `DELETE /api/ynab/stale-mappings` and confirm with "Cleared <total> stale mapping(s)". The button SHALL be disabled while the budget is unverified, the counts are loading or a clear is running.

#### Scenario: Clear after a switch
- **WHEN** the banner reports 2 account mappings and 3 envelope links and an Admin presses "Delete previous-budget mappings"
- **THEN** the rows are deleted and "Cleared 5 stale mapping(s)" appears

### Requirement: Previous-budget banner for non-admins
For a user without the `Admin` role, the previous-budget banner SHALL show the counts and say "An Admin can delete them." instead of offering the delete button.

#### Scenario: Non-admin with previous-budget mappings
- **WHEN** a `User` opens `/settings/ynab` and the selected budget has 1 previous-budget account mapping
- **THEN** the banner shows "1 account mapping(s)" and "An Admin can delete them.", and no delete button
