## MODIFIED Requirements

### Requirement: Normalization intent validation at save
Receipt item create and update requests, including each item of a complete receipt, SHALL accept an optional `normalizationIntent` with `kind` `knownSource`, `confirmExisting`, `confirmNew`, `exclude` or `defer`, a `clientRowId` and a `sourceFingerprint`. A malformed intent SHALL fail the whole save with 400 and code `invalid_normalization_intent`. A stale intent SHALL fail it with 409. A refused save SHALL write nothing.

#### Scenario: Missing fields for the kind
- **WHEN** a request carries `knownSource` without `expectedMappingRevision`, `confirmExisting` without `targetId` and `expectedTargetRevision`, or `confirmNew` without a nonblank `newName`
- **THEN** the server returns 400 with code `invalid_normalization_intent`

#### Scenario: Incompatible fields
- **WHEN** a request carries `rememberSource` with `defer`, a `targetId` with `confirmNew`, a `newName` over 200 characters or a `reason` over 500 characters
- **THEN** the server returns 400 with code `invalid_normalization_intent`

#### Scenario: Description edited after choosing
- **WHEN** a user picks a product for "MILK 2%", changes the description to "MILK 1%" and the client still sends the old fingerprint
- **THEN** the server returns 409 with code `normalization_source_changed` and the receipt is not saved

#### Scenario: Item changed since it was loaded
- **WHEN** an edit's `expectedItemRevision` is not the item's current revision
- **THEN** the server returns 409 with code `normalization_item_changed`

#### Scenario: Chosen product changed
- **WHEN** the chosen identity is no longer active or its revision differs from `expectedTargetRevision`
- **THEN** the server returns 409 with code `normalization_target_changed`

#### Scenario: Remembered rule changed
- **WHEN** the expected mapping revision no longer matches a usable mapping for the source
- **THEN** the server returns 409 with code `normalization_mapping_changed`

#### Scenario: Disabled user confirms
- **WHEN** a caller who is not an enabled user sends `confirmExisting`, `confirmNew` or `exclude`
- **THEN** the server returns 403 with code `review_actor_required`

## ADDED Requirements

### Requirement: A purchase exclusion needs no reason
An `exclude` intent without a nonblank `reason` SHALL be accepted. The purchase SHALL record "Excluded from product grouping" as its exclusion reason, and so SHALL a mapping it remembers with `rememberSource`. A reason that is given SHALL be kept.

#### Scenario: Excluded from the product chooser
- **WHEN** a user clicks "Exclude from product grouping" in receipt entry and saves, sending `exclude` with no `reason`
- **THEN** the receipt saves and the item is `Excluded` with reason "Excluded from product grouping"
