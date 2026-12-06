# normalization-catalog-operations Specification

## Purpose

Defines catalog operations: how an Admin turns a source decision into an approved source mapping and applies it to older purchases. An operation is previewed, approved, then applied in bounded chunks by a background worker, and it can be resumed, cancelled or undone. This spec also covers revoking a mapping and the resolver that reuses active mappings on new purchases. The source key, source list, coverage, candidate shortlist, display labels and mapping history belong to `normalization-catalog`. Product identities belong to `normalized-descriptions`, and ChatGPT suggestion runs belong to `normalization-ai`.

## Requirements

### Requirement: Operation route access
The operation and mapping-revoke routes under `/api/normalization-catalog` SHALL follow the access rules and error shape of `normalization-catalog`: Admin role required, an enabled Admin account, and RFC 9457 problems with the reason in `detail`. Operations SHALL use the exact source key defined there.

#### Scenario: Ordinary user
- **WHEN** a signed-in User calls `POST /api/normalization-catalog/operations/{id}/approve`
- **THEN** the server returns 403 and nothing changes

#### Scenario: Anonymous caller
- **WHEN** an unauthenticated caller calls `POST /api/normalization-catalog/mappings/{id}/revoke`
- **THEN** the server returns 401

### Requirement: Historical preview
`POST /api/normalization-catalog/operations` SHALL create an operation in state `preview` without changing any purchase. It SHALL capture every live purchase of the exact source (as defined in `normalization-catalog`) as a member, with its revisions and prior link. The response SHALL report `total`, `eligible` (total minus protected), `protected` and `remaining`.

#### Scenario: Preview changes nothing
- **WHEN** an Admin previews a mapping for 3 purchases
- **THEN** `total` is 3, no purchase is relinked, no mapping exists yet and no audit entry is written

#### Scenario: Other scopes left out
- **WHEN** the same description exists at another store and with another item code
- **THEN** those purchases are not members of the preview

### Requirement: Preview eligibility
A member SHALL be eligible when its purchase is still owned by a revoked mapping, or needs review and is unlinked, or needs review and is linked while `includeLegacyUnknown` is true. Verified, excluded, Rejected-linked and unavailable purchases SHALL be protected.

#### Scenario: Legacy consent
- **WHEN** a source has 1 unassigned, 1 unknown-legacy and 3 human-reviewed purchases, and `includeLegacyUnknown` is false
- **THEN** the preview reports total 5, eligible 1 and protected 4

#### Scenario: Legacy included
- **WHEN** the same preview is made with `includeLegacyUnknown` true
- **THEN** eligible is 2 and the reviewed purchases stay protected

### Requirement: Preview decision validation
A preview SHALL carry exactly one decision: an existing `targetId` with its `targetRevision`, a `newCanonicalName`, or `exclude: true`. It SHALL return 400 with a `detail`, and no reason code, for an empty `clientRequestId`, no decision, more than one decision, or a new name over 200 characters or with a control character. A missing `source` or other required field SHALL return 400 before the catalog is reached.

#### Scenario: Target and exclusion together
- **WHEN** a preview sends a `targetId` and `exclude: true`
- **THEN** the server returns 400

#### Scenario: Empty body
- **WHEN** a preview body is `{}`
- **THEN** the server returns 400

### Requirement: Preview target check and replay
A preview naming a target that is not Active, or whose revision differs, SHALL return 409 `target_changed`. Repeating a `clientRequestId` by the same Admin with the same decision SHALL return the existing operation. Reusing it with a different decision SHALL return 409 `request_conflict`.

#### Scenario: Stale target
- **WHEN** a preview names a target whose revision has changed
- **THEN** the server returns 409 with code `target_changed`

#### Scenario: Retry after a lost response
- **WHEN** an Admin resends a preview with the same `clientRequestId` and body
- **THEN** the server returns the operation it created the first time

### Requirement: New name collisions
A preview with `newCanonicalName` SHALL return 409 when any product, of any status, already has that canonical or display name, ignoring case. The code SHALL be `pending_identity_requires_review` for a PendingReview product and `name_exists` otherwise. The problem SHALL carry `normalizedDescriptionId` and `normalizedDescriptionStatus` (`pendingReview`, `active` or `rejected`). Nothing SHALL be written.

#### Scenario: Name of a pending product
- **WHEN** an Admin proposes "proposed READABLE name" and a PendingReview product displays "Proposed readable name"
- **THEN** the server returns 409 `pending_identity_requires_review` with that product's id, and the product stays PendingReview

#### Scenario: Name of an active product
- **WHEN** the proposed name equals an Active product's canonical name
- **THEN** the server returns 409 `name_exists` with `normalizedDescriptionStatus` `active`

### Requirement: Suggestion references
The server SHALL accept optional `suggestionRunId`, `suggestionProposalId` and `suggestionRunRevision` on a preview, citing a `normalization-ai` proposal, and SHALL recheck them at approval. All three SHALL be given together, or the server SHALL return 400 with a `detail` and no reason code. A label-only proposal SHALL return 409 `label_review_required`.

#### Scenario: Partial references
- **WHEN** a preview sends `suggestionRunId` alone
- **THEN** the server returns 400

#### Scenario: Label proposal
- **WHEN** a preview cites a label-only proposal
- **THEN** the server returns 409 `label_review_required`

### Requirement: Suggestion freshness and outcome
A cited run SHALL belong to the caller, be ready, match the cited revision and the current prompt version, and its proposal SHALL be pending for the same exact source. Otherwise the server SHALL return 409 `suggestion_changed`. On approval the proposal SHALL be marked `applied` when the decision matches it and `overridden` otherwise.

#### Scenario: Source substituted
- **WHEN** a preview cites a proposal made for a different source
- **THEN** the server returns 409 `suggestion_changed` and creates no operation

#### Scenario: Human override
- **WHEN** an Admin approves a different target than the proposal suggested
- **THEN** the proposal is recorded as `overridden` and sibling proposals stay reviewable

### Requirement: Operation states
An operation SHALL be in one of `preview`, `applying`, `paused`, `undoing`, `undo_paused`, `completed`, `cancelled`, `undone` or `restored`. `preview`, `applying`, `paused`, `undoing` and `undo_paused` are unsettled; the others are settled. Every state change SHALL rotate the operation `revision`.

#### Scenario: Revision rotates
- **WHEN** an operation moves from `applying` to `completed`
- **THEN** its `revision` differs from the one before

### Requirement: Allowed actions
Approve SHALL be allowed from `preview`. Resume SHALL be allowed from `paused`, `applying`, `undo_paused` and `undoing`. Cancel SHALL be allowed from any unsettled state. Undo SHALL be allowed from `applying`, `paused`, `completed`, `cancelled`, `undoing` and `undo_paused`. Any other action SHALL return 409 `operation_state`, unless it is a replay.

#### Scenario: Restored operation is inert
- **WHEN** an Admin tries to resume, cancel or undo a `restored` operation
- **THEN** the server returns 409

#### Scenario: Resume after cancel
- **WHEN** an Admin resumes a `cancelled` operation
- **THEN** the server returns 409

### Requirement: Replayed actions
An action that finds the operation already where it leads SHALL return 200 with the current operation, skip the revision check and change nothing. The replays SHALL be: approve in `applying` or `completed`; resume in `completed` or `undone`; cancel in `cancelled`; undo in `undone`.

#### Scenario: Repeated approval
- **WHEN** an Admin approves an operation that is already `completed`
- **THEN** the server returns 200 with the current operation and writes nothing

#### Scenario: Resume a finished operation
- **WHEN** an Admin resumes a `completed` operation
- **THEN** no purchase or audit entry changes

### Requirement: Approval
`POST /api/normalization-catalog/operations/{id}/approve` SHALL take `expectedRevision`. A missing operation SHALL return 404, and a stale revision SHALL return 409 `operation_changed`. Approval SHALL recheck the target and suggestion. It SHALL return 409 `mapping_exists` when the source already has an active mapping.

#### Scenario: Source already mapped
- **WHEN** a source already has an active mapping and an Admin approves a fresh preview for it
- **THEN** the server returns 409 `mapping_exists` until that mapping is revoked

#### Scenario: Stale approval
- **WHEN** the operation's revision changed after the Admin loaded it
- **THEN** the server returns 409 `operation_changed`

### Requirement: Approval creates the mapping and applies the first chunk
An approval SHALL create an Active product for a new name. It SHALL save an active mapping approved by the caller, then apply up to 100 eligible members in the same request. The response state SHALL be `applying` when members remain and `completed` when none do.

#### Scenario: 205 purchases
- **WHEN** an Admin approves a preview with 205 eligible purchases
- **THEN** the response has state `applying`, `applied` 100 and `remaining` 105

#### Scenario: New name
- **WHEN** an Admin approves a preview with `newCanonicalName` "Beef franks"
- **THEN** an Active product "Beef franks" exists and the mapping points to it

### Requirement: Member conflicts
A chunk SHALL take members in item-id order. A member SHALL become `conflicted`, leaving its purchase untouched, when the purchase or its receipt was deleted, the purchase or receipt changed since the preview, the receipt location no longer matches, or the purchase is no longer eligible.

#### Scenario: Store renamed after preview
- **WHEN** a receipt's location is changed after the preview, even if changed back
- **THEN** its member is `conflicted`, the purchase stays unlinked and no audit entry is written

### Requirement: Applying a member
An applied purchase SHALL be linked to the target, or to no product for an exclusion. Its origin SHALL be `mapped` or `excluded`, and its review SHALL be recorded with approved-mapping evidence. Each applied purchase SHALL get one audit entry. Descriptions, prices, quantities and receipt totals SHALL never change.

#### Scenario: Mapped purchase is verified
- **WHEN** a member is applied
- **THEN** the purchase shows the target, origin `mapped` and review state Verified, with its money fields unchanged

### Requirement: Background continuation
A background worker SHALL continue operations in `applying` or `undoing`, oldest first, one chunk of up to 100 members at a time. It SHALL act as the Admin who approved the mapping and SHALL never call a model or provider.

#### Scenario: Remaining members finish
- **WHEN** an approval leaves 105 members remaining
- **THEN** the worker applies them and the operation becomes `completed` without another request

### Requirement: Failed chunks pause
When a background chunk fails, its writes SHALL roll back and earlier chunks SHALL stay. The operation SHALL move to `paused` (or `undo_paused`) with `errorCode` and `errorDetail`. The code SHALL be the catalog reason, or `storage_failure` for any other error. `POST .../resume` SHALL clear the error and process the next chunk in the request.

#### Scenario: Approver lost Admin role
- **WHEN** the approving Admin is no longer an enabled Admin when the worker runs the next chunk
- **THEN** the operation moves to `paused` with `errorCode` `admin_required`

#### Scenario: Resume continues
- **WHEN** an Admin resumes a `paused` operation with 105 remaining members
- **THEN** 100 more are applied in that request and no earlier audit is repeated

### Requirement: Cancel
`POST /api/normalization-catalog/operations/{id}/cancel` SHALL take `expectedRevision` and return 409 `operation_changed` when stale. Cancelling SHALL revoke the operation's mapping, stop future chunks and keep every change already applied. Purchases verified through that mapping SHALL need review again and keep their product link.

#### Scenario: Cancel part-way
- **WHEN** an Admin cancels an operation with 200 of 205 members applied
- **THEN** the state is `cancelled`, 200 purchases keep the target, the mapping is `revoked` and those 200 purchases need review again

#### Scenario: Cancel a preview
- **WHEN** an Admin cancels a `preview` operation
- **THEN** the state is `cancelled` and no mapping is created

### Requirement: Undo
`POST /api/normalization-catalog/operations/{id}/undo` SHALL take `expectedRevision` and return 409 `operation_changed` when stale. An operation that never created a mapping SHALL return 409 `operation_state`. Undo SHALL revoke the mapping, move to `undoing` and restore applied members in chunks of up to 100. When no applied members remain the state SHALL be `undone`.

#### Scenario: Legacy links restored
- **WHEN** an Admin undoes a completed operation that relinked 105 unknown-legacy purchases
- **THEN** after two chunks the state is `undone` and all 105 purchases point to their previous product with origin `legacy_unknown`

#### Scenario: Undo a cancelled preview
- **WHEN** an Admin undoes an operation that was cancelled before approval
- **THEN** the server returns 409 `operation_state`

### Requirement: Restoring a member
Undo SHALL restore a member's previous product, origin and mapping and give it a new assignment token. A member SHALL become `conflicted`, and its purchase SHALL stay as it is, when the purchase was deleted or changed after apply, its receipt was deleted or changed, or its previous product is now Rejected.

#### Scenario: Later human decision survives
- **WHEN** a person confirms one of two applied purchases after approval and an Admin then undoes the operation
- **THEN** `undone` is 1, the confirmed purchase stays Verified on the target, and the other is unlinked again

### Requirement: Outside changes end an operation
When a product merge redirects an operation's target, an unsettled operation SHALL move to `cancelled` with `errorCode` `target_changed`. A chunk SHALL do the same when the mapping's target or exclusion no longer matches the operation. When a backup restore begins or the ChatGPT connection changes, every unsettled operation, previews included, SHALL move to `restored` with `errorCode` `context_changed`. An operation imported from a backup SHALL arrive as `restored`.

#### Scenario: Connection change
- **WHEN** the ChatGPT connection is changed while an operation is `paused`
- **THEN** the operation becomes `restored` with `errorCode` `context_changed` and accepts no further action

#### Scenario: Merge between chunks
- **WHEN** an Admin merges the target into another product after 100 of 105 members are applied
- **THEN** the operation is `cancelled` with `errorCode` `target_changed`, and resuming it returns 409

### Requirement: Revoke a mapping
`POST /api/normalization-catalog/mappings/{id}/revoke` SHALL take `expectedRevision`. A missing mapping SHALL return 404, and a stale revision on an active mapping SHALL return 409 `mapping_changed`. Revoking SHALL set the state to `revoked`, rotate its revision and stop reuse on new purchases. Purchases verified through it SHALL need review again and keep their links. Revoking a revoked mapping SHALL return 200 unchanged.

#### Scenario: Revoke then re-preview
- **WHEN** an Admin revokes a mapping that verified 100 purchases and then previews the same source
- **THEN** all 100 purchases are eligible again and none is protected

#### Scenario: Already revoked
- **WHEN** an Admin revokes a mapping that is already revoked
- **THEN** the server returns 200 with state `revoked`

### Requirement: Operation history
`GET /api/normalization-catalog/operations` SHALL return the 50 most recent operations of all Admins, newest first. `GET /api/normalization-catalog/operations/{id}` SHALL return one operation, or 404 when it does not exist. An operation SHALL carry its state, revision, source, decision, `mappingId`, `targetName`, counts, `createdAt`, `errorCode` and `errorDetail`.

#### Scenario: Unknown operation
- **WHEN** an Admin reads an operation id that does not exist
- **THEN** the server returns 404

#### Scenario: Another Admin's operation
- **WHEN** an Admin lists operations
- **THEN** operations started by other Admins are included

### Requirement: Approved mappings resolve new purchases
A background resolver SHALL run at least every 30 seconds, and sooner when a description change is signalled. Each cycle SHALL take a bounded batch of live, unlinked, unassigned, non-deferred purchases whose exact source has an active mapping. It SHALL link each to the mapping's Active target, or exclude it, only when the purchase and receipt are unchanged since read.

#### Scenario: Inactive target
- **WHEN** an active mapping points to a product that is no longer Active
- **THEN** the resolver does not link purchases to it

### Requirement: Resolver limits
The resolver SHALL skip purchases reserved by a pending member of an approved operation or by a pending ChatGPT proposal. It SHALL never create products, match by name or similarity, or call a model. An unapproved preview SHALL reserve nothing.

#### Scenario: Snapshot members are reserved
- **WHEN** an approved operation has 5 pending members and a new purchase of the same source is saved
- **THEN** the resolver leaves the 5 members to the operation, and the new purchase uses the mapping

#### Scenario: Preview does not reserve
- **WHEN** a source has only an unapproved preview and an active mapping exists from earlier
- **THEN** the resolver may still link that source's unassigned purchases

### Requirement: Operation review panel
The operation panel SHALL show the source, the decision, the state and the counts (Matching purchases, Eligible, Protected, Applied, Changed since preview, Remaining, Undone). While the state is `applying` or `undoing`, the panel and the history list SHALL poll until the operation settles. A `restored` operation SHALL be explained as backup history, offering no resume or undo, even when a connection change caused it.

#### Scenario: Background progress
- **WHEN** an Admin opens an `applying` operation
- **THEN** the counts refresh on their own until it settles

#### Scenario: Restored operation
- **WHEN** an Admin opens a `restored` operation
- **THEN** the panel explains it is backup history and offers no resume or undo

### Requirement: Operation panel actions
Approve SHALL need the "I reviewed the source, target, and historical scope" checkbox for the current revision. Resume SHALL appear for `paused` and `undo_paused`. "Stop operation and future reuse" SHALL appear for unsettled states. Undo SHALL appear once a mapping exists and undo has not started, and SHALL need its own checkbox. A confirmation SHALL reset when the revision changes.

#### Scenario: Revision changes after confirming
- **WHEN** an Admin ticks the approval checkbox and polling then brings a new revision
- **THEN** the checkbox clears and Approve is disabled again

#### Scenario: Failed action
- **WHEN** an action returns 409
- **THEN** the panel shows the server's `detail` and asks the Admin to refresh before retrying

### Requirement: Operation change notifications
After approve, resume and undo commit, the server SHALL publish toast-suppressed realtime updates for purchases and normalized descriptions (see `realtime-updates`). The resolver SHALL publish one purchase update when it links at least one purchase.

#### Scenario: Approval refreshes other views
- **WHEN** an Admin approves an operation
- **THEN** connected clients are told purchases and normalized descriptions changed, without a toast
