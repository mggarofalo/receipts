# normalization-review-inbox Specification

## Purpose

Defines the review inbox: the Admin list of saved purchases whose product identity still needs review, grouped by exact source, and the optional post-save ChatGPT assistance that the configured owner can switch on. Receipts save at once; the inbox shows what is left to decide, and assistance only queues suggestion requests. Neither the inbox nor assistance ever verifies or changes a purchase. Deciding a source belongs to `normalization-catalog`, ChatGPT runs and their proposals belong to `normalization-ai`, and creating review work when a receipt is saved belongs to `normalized-descriptions`.

## Requirements

### Requirement: Administrator access
Every route under `/api/normalization-inbox` SHALL require the Admin role. An anonymous caller SHALL receive 401 and a signed-in non-Admin SHALL receive 403. The service SHALL also require an enabled Admin account; a locked-out Admin SHALL receive 403 with code `admin_required`. The acting user SHALL always be the signed-in caller, never a value from the body.

#### Scenario: Ordinary user
- **WHEN** a signed-in User calls `GET /api/normalization-inbox`
- **THEN** the server returns 403

#### Scenario: Actor in the body is ignored
- **WHEN** an Admin sends `PUT /api/normalization-inbox/preferences` with an extra `actor` field naming someone else
- **THEN** the request is handled as the signed-in Admin

### Requirement: Error shape
A reasoned inbox rejection SHALL be an RFC 9457 problem document with the reason in `detail`. A 403 and a 409 SHALL also carry the machine `code`, and a 409 SHALL carry any extension members. A 400 and a 404 SHALL carry only `detail`.

#### Scenario: Stale settings conflict
- **WHEN** a settings save is rejected with 409
- **THEN** the body is `application/problem+json` with `detail` and `code` `preferences_changed`

#### Scenario: Bad request
- **WHEN** a settings save is rejected with 400
- **THEN** the body has `detail` and no `code`

### Requirement: Outstanding source groups
`GET /api/normalization-inbox` SHALL list purchases that are live, on a live receipt, in review state NeedsReview and registered as review work with a source fingerprint. It SHALL group them by exact source (trimmed location, description and item code). Groups SHALL be ordered oldest `firstSeen` first. The response SHALL carry `total`, `offset`, `limit` and `items`.

#### Scenario: Two pending sources
- **WHEN** two purchases with different descriptions are saved and need review
- **THEN** the inbox returns `total` 2, each group with `purchaseCount` 1

#### Scenario: Decided purchase leaves
- **WHEN** a purchase in the inbox is verified or excluded
- **THEN** its group no longer counts it, and a group with no purchases left disappears

### Requirement: Source group fields
Each group SHALL carry `sourceHash`, `source`, `purchaseCount`, `receiptCount`, `firstSeen` (the earliest registration time) and up to 5 `receipts`. The receipts SHALL be ordered newest receipt date first, each with `receiptId`, `itemId` and `date`.

#### Scenario: Receipt date stays a calendar date
- **WHEN** a pending purchase is on a receipt dated 2020-02-29
- **THEN** its sample shows `date` "2020-02-29"

#### Scenario: Many receipts
- **WHEN** a source has pending purchases on 8 receipts
- **THEN** `receiptCount` is 8 and `receipts` lists the 5 newest

### Requirement: Inbox paging and search
The list SHALL accept `q`, `offset` (default 0) and `limit` (default 25). `offset` SHALL be at least 0, `limit` 1 to 100, and `q` at most 200 characters; otherwise the server SHALL return 400. A non-blank `q` SHALL match the description or the location, ignoring case.

#### Scenario: Search by store
- **WHEN** an Admin searches "costco"
- **THEN** only groups whose location or description contains "costco" are returned

#### Scenario: Page too large
- **WHEN** an Admin passes `limit=101`
- **THEN** the server returns 400

### Requirement: Assistance state per group
Each group SHALL report `assistanceState`: the state of the owner's suggestion run for that source when one exists, else the state of the owner's attempt (`pending`, `admitting`, `paused` or `auth_required`), else `manual`. The group SHALL also carry `attemptRevision`, `runId`, `errorCode` and `errorDetail`, taking the run's error before the attempt's.

#### Scenario: Assistance off
- **WHEN** assistance was never enabled
- **THEN** every group reports `assistanceState` `manual` and no attempt revision

#### Scenario: Run outcome unknown
- **WHEN** a source's run ended in state `unknown`
- **THEN** its group reports `assistanceState` `unknown`

### Requirement: Reading assistance settings
`GET /api/normalization-inbox/preferences` SHALL return `isOwner`, `enabled`, `model`, `dailyLimit` and `revision`. `isOwner` SHALL be true only when the caller is the ChatGPT owner as defined by `chatgpt-connection` (ChatGPT enabled in configuration and the caller configured as owner). When no settings exist, or another owner saved them, the response SHALL be `enabled` false, `model` null, `dailyLimit` 10 and an all-zero `revision`.

#### Scenario: Other Admin reads settings
- **WHEN** an Admin who is not the configured owner reads the settings
- **THEN** the response has `isOwner` false and shows the owner's saved values

#### Scenario: Never saved
- **WHEN** the owner reads settings that were never saved
- **THEN** the response has `enabled` false, `dailyLimit` 10 and revision `00000000-0000-0000-0000-000000000000`

### Requirement: Settings validation
`PUT /api/normalization-inbox/preferences` SHALL take `enabled`, `model`, `dailyLimit` and `expectedRevision`. `dailyLimit` SHALL be 1 to 100, `model` at most 200 characters, and `model` SHALL be given when `enabled` is true; otherwise the server SHALL return 400. Only the configured owner SHALL save; anyone else SHALL receive 403 `owner_required`.

#### Scenario: Enabled without a model
- **WHEN** the owner saves `enabled` true with no model
- **THEN** the server returns 400

#### Scenario: Another Admin saves
- **WHEN** an Admin who is not the configured owner saves settings
- **THEN** the server returns 403 `owner_required`

### Requirement: Saving assistance settings
A save whose `expectedRevision` differs from the current revision SHALL return 409 `preferences_changed`. A save SHALL store the trimmed model and rotate the revision. It SHALL pause every attempt that has not reached a run with code `settings_changed`, and cancel every in-flight run that assistance started.

#### Scenario: Stale save
- **WHEN** the owner saves with the empty revision after settings were already saved once
- **THEN** the server returns 409 `preferences_changed`

#### Scenario: Turn off cancels queued work
- **WHEN** the owner disables assistance while a run it started is queued
- **THEN** that run is cancelled, no provider request is made and no purchase changes

### Requirement: Retrying a paused attempt
`POST /api/normalization-inbox/sources/{sourceHash}/retry-admission` SHALL take `expectedRevision`. Only the configured owner SHALL retry; anyone else SHALL receive 403 `owner_required`. When the owner has no attempt for that `sourceHash`, the server SHALL return 404. A retry SHALL return the attempt to `pending` under the current settings with its admission count reset. The response SHALL be the current settings.

#### Scenario: Retry after sign-in
- **WHEN** the owner retries an `auth_required` attempt with its current revision
- **THEN** the attempt becomes `pending` and is admitted on a later cycle

#### Scenario: No attempt for the source
- **WHEN** the owner retries a source hash that has no attempt
- **THEN** the server returns 404

### Requirement: Retry preconditions
A retry SHALL return 409 `attempt_changed` unless the revision matches, the attempt never reached a run, its state is `paused` or `auth_required`, and assistance is enabled for the owner.

#### Scenario: Attempt already admitted
- **WHEN** the owner retries an attempt that already has a run
- **THEN** the server returns 409 `attempt_changed`

#### Scenario: Assistance disabled
- **WHEN** the owner retries a paused attempt while assistance is off
- **THEN** the server returns 409 `attempt_changed`

### Requirement: Review work reconciliation
A background worker SHALL reconcile review work periodically. Each cycle SHALL delete review-work markers whose purchase no longer needs review or is no longer live. It SHALL then repair a bounded batch of markers, in item-id order. A repaired marker SHALL take the current fingerprint and revision, and its registration time SHALL reset when the fingerprint changed. Reconciliation SHALL never change a purchase.

#### Scenario: Lost marker
- **WHEN** a pending purchase's marker is deleted and another's fingerprint is cleared
- **THEN** the next cycle restores both markers with current fingerprints, and both purchases still need review

### Requirement: Which markers are repaired
Reconciliation SHALL repair a marker for a live NeedsReview purchase that already has a source fingerprint but no marker, or whose marker lacks a fingerprint or names an older purchase revision. It SHALL never enrol untouched historical purchases.

#### Scenario: Untouched history
- **WHEN** an old purchase needs review but has no fingerprint and no marker
- **THEN** it is not added to the inbox

#### Scenario: Stale marker
- **WHEN** a marker names an older purchase revision and a fingerprint that no longer matches the purchase's source
- **THEN** reconciliation gives it the current fingerprint and revision, and its waiting-since time restarts

### Requirement: Consent ends when ownership changes
When a cycle finds assistance enabled while ChatGPT is disabled in configuration, or the saved owner differs from the configured owner, it SHALL disable assistance and rotate the revision. It SHALL pause outstanding attempts with code `owner_changed` and cancel in-flight runs that assistance started. A ChatGPT connection change SHALL also disable assistance and pause outstanding attempts with code `context_changed`. Who the owner is comes from `chatgpt-connection`.

#### Scenario: Owner reconfigured
- **WHEN** the configured owner changes after assistance was enabled
- **THEN** the next cycle turns assistance off and cancels its queued run without contacting the provider

### Requirement: Automatic admission
After reconciling, each cycle SHALL admit at most one source, and only while assistance is enabled for the configured owner who is still an enabled Admin. It SHALL first take a due `pending` attempt, or an `admitting` attempt whose admission lease expired, oldest first. Otherwise it SHALL create one attempt for the oldest registered source that is unchanged since registration and has no attempt yet.

#### Scenario: Concurrent schedulers
- **WHEN** two schedulers run at once with two pending sources
- **THEN** each source gets exactly one attempt and one run

#### Scenario: Source changed after registration
- **WHEN** a queued source's description is edited before its run starts
- **THEN** the run is cancelled and the provider is never contacted

### Requirement: Admission limits
No new attempt SHALL be created once the owner has `dailyLimit` attempts created since midnight UTC. Each source SHALL get at most one attempt. An attempt SHALL be paused with `admission_limit` after 5 admissions, or with `settings_changed` when its settings revision is stale. Otherwise it SHALL be handed to `normalization-ai` as a request that includes unknown legacy links.

#### Scenario: Daily limit of one
- **WHEN** the daily limit is 1, two schedulers run at 23:59:59 UTC and a third runs one second later
- **THEN** one attempt and one run exist before midnight, and a second of each after it

#### Scenario: Exhausted lease after a crash
- **WHEN** an attempt is `admitting` with 5 admissions and an expired lease
- **THEN** the next cycle pauses it without contacting the provider

### Requirement: Admission failures
A refused admission SHALL record its code and a `detail` cut to 1000 characters. `not_connected`, `not_configured` and `connection_changed` SHALL move it to `auth_required`. `source_changed`, `source_reserved`, `invalid_model` or a fifth failure SHALL move it to `paused`. Other refusals SHALL return it to `pending` after a back-off that doubles with each admission. An unexpected error SHALL use code `admission_unavailable`.

#### Scenario: Provider not connected
- **WHEN** admission fails because ChatGPT is not connected
- **THEN** the attempt is `auth_required` and the owner sees "Retry assistance"

#### Scenario: Transient failure
- **WHEN** the second admission fails with a transient code
- **THEN** the attempt is `pending` again with a longer back-off than after the first failure

### Requirement: Uncertain requests are not replayed
An attempt that has been handed to a run SHALL never be admitted again by the scheduler. A run whose outcome is unknown SHALL need an explicit retry from the owner.

#### Scenario: Unknown run
- **WHEN** both admitted runs end in state `unknown`
- **THEN** the next cycle admits nothing and the provider is not contacted again

### Requirement: Assistance never changes purchases
Inbox reads, settings changes, reconciliation, scheduling and retries SHALL never link, verify, exclude or otherwise change a purchase. When assistance is disabled the inbox SHALL still list every pending group for manual review, and no provider request SHALL be made.

#### Scenario: Manual review only
- **WHEN** assistance is disabled and two purchases need review
- **THEN** both groups are listed as `manual`, the provider is never contacted and both purchases are unchanged

### Requirement: Inbox panel
The Catalog tab SHALL open with "Saved purchases needing review". It SHALL show a search box (debounced, resetting to page 1), the number of source groups and server paging, and SHALL refetch periodically. An empty page SHALL say "No pending purchases in this view."

#### Scenario: Search resets paging
- **WHEN** an Admin on page 3 types a search
- **THEN** the list returns to page 1 and requests the new search once typing pauses

#### Scenario: Nothing pending
- **WHEN** no group matches
- **THEN** the panel says "No pending purchases in this view."

### Requirement: Inbox group card
Each group SHALL show the description, location, item code, purchase and receipt counts, the waiting-since date, the assistance state, any error detail and links to up to 5 receipts. "Review source" SHALL open the catalog source review. The owner SHALL see "View suggestions or retry" when a run exists, and "Retry assistance" for a `paused` or `auth_required` attempt with no run while assistance is on.

#### Scenario: Review a group
- **WHEN** an Admin chooses "Review source" on a group
- **THEN** the catalog source review opens for that exact source

#### Scenario: Retry refused
- **WHEN** a retry returns 409
- **THEN** the panel shows the server's `detail` in an alert

### Requirement: Assistance settings form
Only the owner SHALL see "Post-save ChatGPT suggestions", collapsed, with its on/off state. The form SHALL offer an enable checkbox, a model picker from the connected models, and "New source requests per UTC day" from 1 to 100. Save SHALL be disabled while enabled with no model, and SHALL send the revision the form loaded.

#### Scenario: Not the owner
- **WHEN** an Admin who is not the owner opens the Catalog tab
- **THEN** no assistance settings form is shown

#### Scenario: Model required
- **WHEN** the owner ticks the enable checkbox with no model chosen
- **THEN** "Save assistance settings" is disabled

### Requirement: Settings form failures
A failed save SHALL show the server's `detail` and offer "Reload saved settings and discard these edits". If the settings cannot be loaded, the panel SHALL say "Assistance settings could not be loaded. Manual review is still available." with a retry, and the inbox list SHALL still work.

#### Scenario: Stale settings
- **WHEN** the owner saves and the server returns 409
- **THEN** the form shows the reason and offers to reload the saved settings

#### Scenario: Settings fail to load
- **WHEN** the settings request fails
- **THEN** the panel shows the load failure with a retry, and the inbox list still works
