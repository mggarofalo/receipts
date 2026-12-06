# organization-discovery Specification

## Purpose

Defines organization discovery: a local background scan that records which purchases are open to future category assistance, grouped by exact source. It runs only while category assistance is switched on, never contacts a provider, and never changes a purchase or its classification. Its only outward view is an aggregate progress read. Consent, Jev requests and classification writes belong to `category-assistance`; which purchases count as eligible for automation is defined in `purchase-classification`.

## Requirements

### Requirement: Runs only while assistance is on
Discovery SHALL run only while category assistance settings are enabled and valid: a provider and model are set and the daily and pending limits are within the ranges defined in `category-assistance`. While that is not true, the worker SHALL start no run and capture nothing. Queued changes SHALL be kept, not acknowledged. Turning assistance off SHALL stop discovery at the next pass, including a pass that was waiting when the change committed.

#### Scenario: Assistance off
- **WHEN** no Admin has turned category assistance on
- **THEN** the worker creates no discovery run and records no purchase

#### Scenario: Turned off mid-pass
- **WHEN** an Admin turns assistance off while a discovery pass waits for the settings lock
- **THEN** that pass captures nothing, and the queued changes remain for a later run

### Requirement: Each run belongs to one context
A run SHALL belong to one assistance settings revision, one backup-restore generation and one taxonomy revision. When any of the three changes, the active run SHALL become `stale` without acknowledging queued work. The next pass SHALL start a new run that scans every purchase again. A restart SHALL resume the active run from its saved position.

#### Scenario: Taxonomy edited
- **WHEN** an Admin edits the taxonomy while discovery is watching
- **THEN** the active run becomes `stale`, and a new run rescans all purchases

#### Scenario: Restart
- **WHEN** the API restarts while a run is scanning
- **THEN** the next pass continues the same run after the last captured purchase

### Requirement: Initial scan then watch
A new run SHALL record the highest purchase ID that exists when it starts. It SHALL be `scanning` and capture purchases up to that ID, in ID order, a bounded page per pass. When a pass reaches that ID, the run SHALL become `watching`. A run that starts with no purchases SHALL start as `watching`.

#### Scenario: 450 purchases
- **WHEN** a run starts on a database with 450 purchases
- **THEN** it captures them over several passes, in ID order, and is then `watching`
- **AND** a purchase added after the run started is captured through the change queue

### Requirement: Changes are captured again
The database SHALL queue a purchase for capture when it is added, changed or deleted, or its current classification changes. It SHALL queue every purchase of a receipt whose store, normalization revision or deletion state changes. A change to a historical group disposition or a category assistance review preference SHALL queue that exact source.

#### Scenario: Manual choice after capture
- **WHEN** a person gives an observed purchase a manual category
- **THEN** the next pass records that purchase as `protected`

#### Scenario: Leave as is
- **WHEN** a person marks a source **Leave as is** in historical reclassification
- **THEN** a later pass records each purchase of that source as `protected`

### Requirement: Queued changes drain in bounded passes
Each pass SHALL take a bounded page of queued purchases and of one queued source's purchases. It SHALL acknowledge them in the same transaction as their capture. A change committed during a pass SHALL be captured by a later pass, not lost.

#### Scenario: Edit during a pass
- **WHEN** a purchase already captured in this pass is edited before the pass commits
- **THEN** a later pass captures it again with the edit

### Requirement: Each captured purchase gets one state
Every captured purchase SHALL get exactly one state. `unavailable`: it or its receipt is deleted or missing. `protected`: it is not eligible for automation under `purchase-classification` "Automation eligibility", or its exact source has a recorded disposition or a review preference that is not `active` or has exclusions. `invalid_source`: its store, description and item code do not form a valid source key. `observed`: none of these apply.

#### Scenario: Mixed purchases
- **WHEN** a run captures five purchases: two untyped, one with a manual choice, one deleted, one with description " "
- **THEN** two are `observed`, one `protected`, one `unavailable` and one `invalid_source`

#### Scenario: Legacy label
- **WHEN** an untyped purchase still carries the legacy category text "Groceries"
- **THEN** it is `observed`

### Requirement: Observed purchases are grouped by exact source
Each observed purchase SHALL be attached to its exact source: the store, description and item code as stored. Sources that differ only in whitespace SHALL stay separate. Purchases in other states SHALL have no source.

#### Scenario: Trailing space
- **WHEN** two observed purchases at "Costco" read "MILK" and "MILK "
- **THEN** discovery records two sources

### Requirement: Discovery has no effects
Discovery SHALL NOT send any request to Jev or another provider, and SHALL work while the provider is unavailable. It SHALL NOT change receipts, purchases, classifications, dispositions or review preferences. It SHALL NOT write audit log entries. Observed means captured, never authorized to apply.

#### Scenario: Provider unavailable
- **WHEN** assistance is on but Jev is unreachable
- **THEN** discovery still scans and watches, and makes no provider request

### Requirement: Background schedule
The worker SHALL run passes repeatedly in the running API, each with a time limit. A failed or cancelled pass SHALL roll back its captures, cursor and acknowledgements together, log only the exception type, and retry on the next pass. The worker SHALL NOT run in the command-line tools or during API contract generation.

#### Scenario: Failed pass
- **WHEN** a pass fails after capturing part of a page
- **THEN** nothing from that pass is kept, and the next pass captures the same purchases

### Requirement: Progress read
`GET /api/category-assistance/discovery` SHALL be open to any signed-in user and return 401 to an anonymous caller. It SHALL return `discovery` (`enabled`, `state`, `sourceGroups`, `observedItems`, `protectedItems`, `unavailableItems`, `invalidSourceItems`, `updatedAt`), `capability` and `automaticClassificationAvailable`. Counts SHALL cover only the current context's run; the four item counts add up to its captured purchases. No description, store, item code or purchase ID SHALL appear.

#### Scenario: Ordinary user
- **WHEN** a user with the User role reads discovery progress
- **THEN** the server returns 200 with aggregate counts only

#### Scenario: Anonymous
- **WHEN** an unauthenticated caller reads discovery progress
- **THEN** the server returns 401

### Requirement: Progress states
When assistance is off or invalid, `discovery` SHALL be `enabled` false, `state` `disabled`, every count 0 and `updatedAt` null. When assistance is on but no run matches the current context, it SHALL be `state` `awaiting_run` with zero counts. Otherwise `state` SHALL be the run's `scanning` or `watching`, and `updatedAt` the end of its latest pass. `sourceGroups` SHALL count distinct sources of observed purchases.

#### Scenario: Just turned on
- **WHEN** an Admin turns assistance on and the worker has not yet run
- **THEN** discovery shows `awaiting_run` with zero counts

### Requirement: Capability is reported, not acted on
`capability` SHALL be the provider capability in lower case: `unknown`, `disabled`, `unavailable` or `ready`. `automaticClassificationAvailable` SHALL always be false. A `ready` capability SHALL NOT start any effect from discovery.

#### Scenario: Provider ready
- **WHEN** Jev is ready and discovery has observed 2 purchases
- **THEN** the response shows `capability` `ready` and `automaticClassificationAvailable` false
