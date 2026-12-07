# normalization-ai Specification

## Purpose

Defines ChatGPT normalization suggestion runs for catalog source groups. It covers how runs are requested from Catalog, which sources are eligible, what data is sent to the model and what the owner is told before sending, how the background worker dispatches runs and validates the model's reply, and how runs are listed, cancelled, retried and expired. It also covers the retired per-purchase workflow and the synthetic evaluation commands. Signing in, credentials, connection status and the effects of a connection change belong to `chatgpt-connection`. Approving a suggestion or applying it to history belongs to `normalization-catalog`, post-save suggestions for new purchases to `normalization-review-inbox`, and the normalized names themselves to `normalized-descriptions`.

## Requirements

### Requirement: Runs belong to the connection owner
The run routes (`/source-runs`, `/runs`, `/runs/{id}`, and its `cancel`, `retry` and `apply`) SHALL follow the owner rule defined in `chatgpt-connection`, which sets the 401, 403 and 503 answers. A run SHALL be visible only to the owner who created it.

#### Scenario: Ordinary user
- **WHEN** a user with the User role calls `GET /api/normalization-ai/runs`
- **THEN** the server returns 403 without a body

#### Scenario: Another Admin
- **WHEN** an Admin who is not the configured owner calls `POST /api/normalization-ai/source-runs`
- **THEN** the server returns 403 with code `owner_required` and a `detail`

#### Scenario: Integration switched off
- **WHEN** `ChatGpt:Enabled` is false and the owner calls `GET /api/normalization-ai/runs`
- **THEN** the server returns 503 with code `not_configured`

### Requirement: Request suggestions for source groups
`POST /api/normalization-ai/source-runs` SHALL take a `clientRequestId`, a `model` and 1 to 50 `sources`. Each source has a store `location`, a `description`, an optional `itemCode`, `includeLegacyUnknown` and `labelOnly`. Source keys SHALL be compared after trimming outer U+0020 spaces. A valid request SHALL create a `queued` run with one pending proposal per source and return it with 200.

#### Scenario: Valid request
- **WHEN** the connected owner requests suggestions for 3 distinct sources with an available model
- **THEN** the server returns 200 with a `queued` run holding 3 pending proposals

### Requirement: Source-run request validation
The server SHALL return 400 with a `detail` for an empty request ID, fewer than 1 or more than 50 sources, an empty model or one over 200 characters, a repeated source, or a blank description. It SHALL return 400 with a `detail` for a model not in the connection's list, 409 `provider_busy` while the connection is busy, and 409 `not_connected` without bound credentials (see `chatgpt-connection`). No run SHALL be created. A 400 carries only the `detail`, without a reason code.

#### Scenario: Too many sources
- **WHEN** the owner selects 51 sources
- **THEN** the server returns 400 and no run is created

#### Scenario: Same source twice
- **WHEN** the owner sends "MILK" at "Costco" and " MILK " at "Costco"
- **THEN** the server returns 400 because the source repeats

#### Scenario: Not signed in
- **WHEN** the owner requests suggestions with no bound credentials
- **THEN** the server returns 409 with code `not_connected`

### Requirement: Idempotent request IDs
A request ID SHALL identify one request per owner. Repeating a source-run request with the same ID and the same model, sources and options SHALL return the existing run without starting another, even after its payload has expired. Reusing the ID with different inputs SHALL return 409 with code `request_conflict`.

#### Scenario: Network retry
- **WHEN** the client resends an identical source-run request with the same request ID
- **THEN** the server returns the run it created the first time

#### Scenario: Changed selection
- **WHEN** the client reuses a request ID with a different source list
- **THEN** the server returns 409 with code `request_conflict`

### Requirement: Eligible sources
A normal source SHALL need a live purchase that needs review and either has no identity, already has one when `includeLegacyUnknown` is true, or lost its approved mapping to a revoke. That purchase SHALL NOT be linked to, or spelled like, a rejected identity, and catalog protection (see `normalization-catalog`) SHALL allow it. Otherwise the server SHALL return 409 with code `source_changed`.

#### Scenario: Protected source
- **WHEN** every purchase of a selected source has a manual decision
- **THEN** the server returns 409 with code `source_changed` and creates no run

### Requirement: Display-name-only sources
A `labelOnly` source SHALL be linked to exactly one identity, or the server SHALL return 409 `label_source_ambiguous`. That identity SHALL be active. A pending identity SHALL return 409 `pending_identity_requires_review` and an inactive one 409 `label_target_inactive`, each with the extensions `normalizedDescriptionId` and `normalizedDescriptionStatus`. A `labelOnly` suggestion SHALL never reassign purchases.

#### Scenario: Pending identity
- **WHEN** the owner asks for a display-name suggestion for a source linked to one identity that awaits review
- **THEN** the server returns 409 `pending_identity_requires_review` with that identity's ID and status `pendingReview`

### Requirement: Source reservations
A source with a pending proposal in a queued, running, ready or unknown run SHALL be reserved. Requesting it again SHALL return 409 with code `source_reserved`. Cancelling, expiring or deciding that proposal SHALL release it.

#### Scenario: Requested twice
- **WHEN** the owner requests "BF FRANKS 8CT" at "Costco" while an earlier run for it is `ready`
- **THEN** the server returns 409 with code `source_reserved`

### Requirement: Pending-run limit
Each owner SHALL have at most `ChatGpt:PendingRunLimit` outstanding runs, default 10, clamped to 1–100. Queued, running and unknown runs count, and so do ready runs with a pending proposal. At the limit the server SHALL return 409 `pending_run_limit`. If the owner lost the Admin role, is locked out, or the connection changed during admission, the server SHALL return 409 `connection_changed`.

#### Scenario: Limit reached
- **WHEN** the owner has 10 outstanding runs and requests another
- **THEN** the server returns 409 with code `pending_run_limit`

#### Scenario: Cancelling frees capacity
- **WHEN** the owner cancels one of those runs and requests again
- **THEN** the new run is created

### Requirement: What is sent to the model
A request SHALL send, per source, only an opaque ID, the description, the `labelOnly` flag and its candidates. A candidate SHALL carry its ID, canonical name, display label and up to 3 approved example descriptions, each marked `same-store-and-code` or `other-store-or-code`. Stores, item codes, prices, dates, quantities, receipt IDs and accounts SHALL NOT be sent. A payload over 64 KiB SHALL return 400 with a `detail` and no reason code.

#### Scenario: Store not sent
- **WHEN** a source "BF FRANKS 8CT" at "Costco" with code 1234 is dispatched
- **THEN** the prompt contains "BF FRANKS 8CT" and its candidates, but not "Costco" or 1234

#### Scenario: Display-name request
- **WHEN** a `labelOnly` source is dispatched
- **THEN** its only candidate is its current identity

### Requirement: Candidates are captured at request time
The server SHALL choose each source's candidates when the run is created, from the catalog's shortlist (see `normalization-catalog`). The run SHALL keep them unchanged, and a retry SHALL reuse them rather than search again.

#### Scenario: Catalog changed before retry
- **WHEN** a new identity is created after a run failed and the owner retries it
- **THEN** the retry sends the original candidate list

### Requirement: Background dispatch
A background worker SHALL dispatch at most one run at a time per deployment, oldest queued first. A running run SHALL be held by a time-limited lease; when the lease lapses the run becomes `unknown`. While the integration is disabled the worker SHALL dispatch nothing and SHALL only run the retention sweep.

#### Scenario: Two queued runs
- **WHEN** two runs are queued
- **THEN** the older one is sent first, and the second waits until the first leaves `running`

### Requirement: Checks before dispatch
Before sending a run, the worker SHALL fail a retired per-purchase run with `workflow_retired` and one saved with an older protocol with `unsupported_protocol`. It SHALL cancel a run with `connection_changed` when the owner or generation changed or the owner is no longer an active Admin. It SHALL cancel a post-save run whose purchase changed with `source_changed`.

#### Scenario: Owner demoted before dispatch
- **WHEN** the owner loses the Admin role while their run is queued
- **THEN** the worker cancels the run with code `connection_changed` and sends nothing

### Requirement: Model output is validated
The reply SHALL hold exactly one result per source ID and nothing else, with a reason of 1 to 300 characters. A `same` result SHALL name a supplied candidate. A `different` result SHALL give a new name of 1 to 200 characters and is not allowed for `labelOnly` sources. Any other shape SHALL fail the run with code `invalid_output`, and no proposal SHALL be kept.

#### Scenario: Unknown candidate
- **WHEN** the model answers `same` with a candidate ID it was not given
- **THEN** the run becomes `failed` with code `invalid_output`, and no proposal is kept

### Requirement: Proposal outcomes
A valid reply SHALL make the run `ready`. `same` SHALL become a `reuse` proposal with the target's revision, name and display label. `different` SHALL become a `create` proposal. `insufficient` SHALL become `abstain` in state `abstained`. A `labelOnly` reuse with no new display name, or one equal to the current name ignoring case, SHALL become `no_change`. A proposal SHALL never change the catalog by itself.

#### Scenario: Insufficient evidence
- **WHEN** the model answers `insufficient` for a source
- **THEN** that proposal becomes `abstained`, and no identity is created

### Requirement: Failures before the request
A runner that is busy before starting SHALL requeue the run with code `runner_busy` and try again shortly. Once 5 minutes have passed since the run was created, it SHALL fail the run with `runner_busy_timeout`. Any other runner failure proven to precede the request SHALL fail the run with that runner's code.

#### Scenario: Busy runner
- **WHEN** the command-line probe holds the runner while a run is dispatched
- **THEN** the run returns to `queued` with code `runner_busy` and is sent once the runner is free

### Requirement: Uncertain outcomes are never replayed
A provider error after the request may have started, an interruption, or a lapsed lease SHALL make the run `unknown` with code `unknown_outcome`. An unknown or failed run SHALL never be retried automatically. A late result for a run that was cancelled or fenced by a connection change (see `chatgpt-connection`) SHALL be discarded. If the owner stops being an active Admin during inference, the run SHALL be cancelled with `owner_changed`.

#### Scenario: Worker crash
- **WHEN** a running run's lease expires without a result
- **THEN** the run becomes `unknown` with code `unknown_outcome`, and no new request is sent

### Requirement: List and read runs
`GET /api/normalization-ai/runs` SHALL return the owner's 50 most recent runs, newest first. `GET /api/normalization-ai/runs/{id}` SHALL return one run, or 404 with a `detail` when it does not exist or belongs to another owner. A run SHALL show its `state`, `model`, times, `errorCode`, `errorDetail`, reported token `usage`, `revision`, `clientRequestId` and `proposals`.

#### Scenario: Another owner's run
- **WHEN** a newly configured owner reads a run created by the previous owner
- **THEN** the server returns 404

### Requirement: Cancel a run
`POST /api/normalization-ai/runs/{id}/cancel` SHALL move a queued, running, ready, failed or unknown run to `cancelled` with code `cancelled`, releasing its reservations. Cancelling a ready run discards its pending suggestions. A repeat cancel SHALL return the run unchanged with 200. An applied or expired run SHALL return 409 `run_conflict`. Cancel SHALL NOT undo usage already incurred.

#### Scenario: Discard ready suggestions
- **WHEN** the owner cancels a `ready` run
- **THEN** the run becomes `cancelled`, and its sources can be requested again

#### Scenario: Expired run
- **WHEN** the owner cancels an `expired` run
- **THEN** the server returns 409 with code `run_conflict`

### Requirement: Explicit retry
`POST /api/normalization-ai/runs/{id}/retry` SHALL need a new `clientRequestId`, or return 400. Only a `failed` or `unknown` run SHALL be retryable; another state SHALL return 409 `run_conflict`. A retry SHALL cancel the original with code `retried` and create a new `queued` run with the same model, sources and candidates. A post-save inbox item SHALL follow the new run. Repeating the same retry request ID SHALL return the same new run.

#### Scenario: Retry an unknown run
- **WHEN** the owner retries an `unknown` run with a fresh request ID
- **THEN** the original becomes `cancelled` with code `retried`, and a new `queued` run is returned

#### Scenario: Retry a ready run
- **WHEN** the owner retries a `ready` run
- **THEN** the server returns 409 with code `run_conflict`

### Requirement: Retry rechecks the sources
A retry SHALL return 409 `unsupported_protocol` for a run saved with an older protocol and `connection_changed` after a connection change. It SHALL return `source_changed` when a purchase, receipt or display-name identity changed or became protected. It SHALL return `source_reserved` or `pending_run_limit` as a new request would. A rejected retry SHALL leave the original run unchanged.

#### Scenario: Purchase edited
- **WHEN** a purchase in a failed run was edited and the owner retries
- **THEN** the server returns 409 with code `source_changed`, and the original stays `failed`

### Requirement: Per-purchase workflow is retired
`POST /api/normalization-ai/runs/{id}/apply` SHALL never apply anything. It SHALL return 409 `workflow_retired` for a run from the retired per-purchase workflow and 409 `catalog_review_required` for a catalog run. Retrying a per-purchase run SHALL return 409 `workflow_retired`, and the worker SHALL fail a queued one with that code. Per-purchase runs SHALL stay readable and cancellable.

#### Scenario: Apply a catalog run
- **WHEN** the owner posts to apply on a catalog source run
- **THEN** the server returns 409 with code `catalog_review_required`

### Requirement: Retention of unaccepted suggestions
Runs created more than `ChatGpt:UnacceptedRetentionDays` ago (default 30, clamped 1–365) SHALL lose their unaccepted proposals. A queued, ready, unknown, failed or cancelled run SHALL then become `applied` if accepted proposals remain, otherwise `expired`, with code `expired`. A running run SHALL never be swept. The run record SHALL remain, so its request ID stays idempotent.

#### Scenario: Old queued run
- **WHEN** a run waited `queued` for 31 days while the integration was disabled
- **THEN** it becomes `expired` and is never sent to the provider

#### Scenario: Partly accepted run
- **WHEN** an applied run past the cutoff has one approved and two abstained proposals
- **THEN** only the approved proposal is kept

### Requirement: Requesting suggestions from Catalog
The Catalog SHALL let the owner select up to 50 source descriptions, choose a model, and opt into **Improve display names only** or **Include unknown legacy assignments**. It SHALL state that descriptions, candidate names and approved examples go to OpenAI on the owner's plan, without store, item code, prices, totals or payment details. Submit SHALL be enabled only for a connected, non-busy owner with an available model.

#### Scenario: Not connected
- **WHEN** the owner opens Catalog without credentials
- **THEN** the submit button is disabled and the page says to connect ChatGPT in the ChatGPT tab

#### Scenario: Double submit
- **WHEN** the owner submits the same selection twice
- **THEN** both requests carry the same request ID

### Requirement: Following a run in Catalog
An open run SHALL refresh by itself while queued or running. It SHALL offer **Cancel request** while queued, running, failed or unknown, **Discard suggestions** when ready, and **Retry as a new request** when failed or unknown. An unknown run SHALL warn that a retry may consume allowance again. A run failed for sign-in or connection reasons SHALL link to the ChatGPT connection settings.

#### Scenario: Uncertain outcome
- **WHEN** the owner opens an `unknown` run
- **THEN** the run warns that no validated result was saved and a retry may consume allowance again

### Requirement: Recent runs in the ChatGPT tab
For the connection owner, the ChatGPT tab (see `chatgpt-connection`) SHALL list recent runs as date / model / state and open a run on selection. It SHALL offer **Request suggestions in Catalog**. Opening a catalog source run SHALL offer **Review these source suggestions in Catalog**, and a run from the retired per-purchase workflow SHALL open read-only with **Discard suggestions** when ready.

#### Scenario: Recent runs
- **WHEN** the owner opens the tab and has two runs
- **THEN** each run is listed as date / model / state and opens on selection

### Requirement: Command-line evaluations
The API SHALL accept `--chatgpt-evaluate MODEL example|holdout REPORT_PATH` and `--chatgpt-evaluate-catalog MODEL example|holdout REPORT_PATH`. They SHALL require the bound connection and a listed model (see `chatgpt-connection`). They SHALL send only an embedded synthetic corpus, never read or change the receipt database, and refuse to overwrite an existing report. Errors and exit codes follow `chatgpt-connection`.

#### Scenario: Existing report
- **WHEN** an operator runs an evaluation with a report path that already exists
- **THEN** the command exits 1 without sending any inference request

#### Scenario: Connection rotated mid-evaluation
- **WHEN** the connection generation changes while an evaluation is running
- **THEN** the command stops before the next case
