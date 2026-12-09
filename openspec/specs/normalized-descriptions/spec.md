# normalized-descriptions Specification

## Purpose

Defines normalized descriptions: the canonical product identity that a receipt item's free-text description resolves to. It covers the Admin registry at `/api/normalized-descriptions` and its page at `/admin/normalized-descriptions` (Review Queue, Registry and Maintenance tabs), the identity status lifecycle, and what a receipt save does with an item's product choice. It also covers the product chooser and its two lookup endpoints used during receipt entry. Source-group review, scoped mapping previews and the catalog worker belong to `normalization-catalog`. Applying approved mappings to later purchases and what a mapping revoke does to purchases belong to `normalization-catalog-operations`. Candidate retrieval channels and limits belong to `normalization-catalog`. The review inbox belongs to `normalization-review-inbox`, ChatGPT suggestions to `normalization-ai`, and embeddings and the embedding coverage report to `embedding-runtime`.

## Requirements

### Requirement: Admin-only registry
Every operation under `/api/normalized-descriptions` SHALL require the Admin role. A signed-in caller without it SHALL receive a bodiless 403, and an unauthenticated caller SHALL receive 401. The client SHALL serve `/admin/normalized-descriptions` only to Admins and SHALL list it in the command palette only for Admins.

#### Scenario: Non-admin lists the registry
- **WHEN** a signed-in User without the Admin role sends `GET /api/normalized-descriptions`
- **THEN** the server returns 403

#### Scenario: Non-admin opens the page
- **WHEN** a non-admin navigates to `/admin/normalized-descriptions`
- **THEN** the admin route guard does not render the page

### Requirement: Identity shape
An identity SHALL have an immutable `canonicalName` (the matched receipt text), an optional `displayLabel`, a `displayName` (the label, else the canonical name), a `status` of `active`, `pendingReview` or `rejected`, and a `createdAt`. A response SHALL also carry its live linked items as `linkedItemCount`, `lastSeen` and `sampleRawDescriptions`, the item templates that declare it, and the nearest neighbour recorded when it became pending.

#### Scenario: Labelled identity
- **WHEN** an identity has canonical name "MILK 2% GAL" and display label "Milk"
- **THEN** its response has `canonicalName` "MILK 2% GAL", `displayLabel` "Milk" and `displayName` "Milk"

#### Scenario: Trashed items are not counted
- **WHEN** an identity has 3 linked receipt items and 1 of them is in the trash
- **THEN** its `linkedItemCount` is 2, and `sampleRawDescriptions` holds at most 3 distinct descriptions from the 2 live items in ascending order

#### Scenario: Nothing linked
- **WHEN** an identity has no live linked items
- **THEN** `lastSeen` is null and `sampleRawDescriptions` is empty

#### Scenario: Last seen
- **WHEN** an identity's latest live linked item is on a receipt dated 2026-11-03
- **THEN** `lastSeen` is 2026-11-03 at midnight UTC

#### Scenario: Template evidence
- **WHEN** live templates "Milk" and "Gallon of milk" both declare an identity
- **THEN** `linkedTemplateName` is "Gallon of milk", `linkedTemplateId` is that template's ID, and `linkedTemplateCount` is 2

#### Scenario: No comparison recorded
- **WHEN** no near-miss comparison was recorded for an identity
- **THEN** `nearestNeighbourName` and `nearestNeighbourSimilarity` are both null

### Requirement: List and read identities
`GET /api/normalized-descriptions` SHALL return a page with `items`, `totalCount` (all matching rows), `offset` and `limit`, ordered by display name, then ID. A `status` filter SHALL accept repeated and comma-separated `Active`, `PendingReview` and `Rejected`, in any case. A `q` SHALL match part of the display label or canonical name, in any case. `limit` SHALL default to 50, maximum 200. `GET .../{id}` SHALL return one identity or a bodiless 404.

#### Scenario: Two statuses in one parameter
- **WHEN** an Admin sends `GET /api/normalized-descriptions?status=active,PendingReview`
- **THEN** the page contains both active and pending-review identities

#### Scenario: Only blank tokens
- **WHEN** an Admin sends `status=,`
- **THEN** the list is not filtered by status

#### Scenario: Unknown status
- **WHEN** an Admin sends `status=Archived`
- **THEN** the server returns 400 with `detail` "status must be 'Active', 'PendingReview' or 'Rejected' when provided"

#### Scenario: Limit too large
- **WHEN** an Admin sends `limit=201`
- **THEN** the server returns 400 with `detail` "limit must be between 1 and 200"

#### Scenario: Search finds the matched text
- **WHEN** an identity displays as "Milk" with canonical name "MILK 2% GAL" and an Admin searches `q=gal`
- **THEN** that identity is in the results

#### Scenario: Empty ID
- **WHEN** an Admin requests `GET /api/normalized-descriptions/00000000-0000-0000-0000-000000000000`
- **THEN** the server returns 400 with `detail` "id must not be empty"

### Requirement: Status lifecycle
An identity's status SHALL move only from `pendingReview` to `active` or `rejected`, from `active` to `pendingReview` or `rejected`, and from `rejected` to `active`. `PATCH /api/normalized-descriptions/{id}/status` SHALL take `expectedStatus` and `status`. It SHALL return 204 when the identity moved or already has that status, and a bodiless 404 when it does not exist. It SHALL return 409 with a `currentStatus` extension when the status is no longer `expectedStatus` or the move is not allowed.

#### Scenario: Approve a pending identity
- **WHEN** an Admin sends `expectedStatus` `pendingReview` and `status` `active` for a pending identity
- **THEN** the server returns 204, the identity is active, and a normalized-description change notification is published

#### Scenario: Status changed since it was read
- **WHEN** an Admin sends `expectedStatus` `pendingReview` and `status` `rejected` for an identity that another Admin already made active
- **THEN** the server returns 409 with `detail` "This entry's status changed since you loaded it. Nothing was changed. Reload and try again." and `currentStatus` "active"

#### Scenario: Move not allowed
- **WHEN** an Admin sends `expectedStatus` `rejected` and `status` `pendingReview` for a rejected identity
- **THEN** the server returns 409 with `detail` "An entry cannot move from rejected to pendingReview." and `currentStatus` "rejected"

#### Scenario: Already there
- **WHEN** an Admin asks to make an already active identity active, with a stale `expectedStatus`
- **THEN** the server returns 204 and nothing changes

### Requirement: Leaving active revokes mappings
When an identity moves from `active` to another status, every active scoped source mapping that targets it SHALL be revoked in the same transaction; `normalization-catalog-operations` defines what a revoke does to purchases. Purchases verified for that identity SHALL return to NeedsReview, because their target is no longer active. A move to `pendingReview` SHALL NOT unlink any receipt item.

#### Scenario: Send back to review
- **WHEN** an Admin moves an active identity with an approved scoped mapping and 4 linked items to `pendingReview`
- **THEN** the mapping is revoked, the 4 items stay linked, and their purchases await review

### Requirement: Rejection unlinks and remembers
A move to `rejected` SHALL keep the row as a tombstone. It SHALL unlink every receipt item and item template that points at it, trashed ones included, and record each one for a later reinstatement. An unlinked item SHALL get origin `unassigned`, no mapping and a new assignment ID, and SHALL await review. Templates SHALL be kept. Records another identity's rejection kept for the same items and templates SHALL be dropped. A `Reject` audit entry SHALL be written.

#### Scenario: Reject a pending identity
- **WHEN** an Admin rejects a pending identity with 2 live linked items, 1 trashed linked item and 1 template
- **THEN** all 3 items and the template are unlinked
- **AND** the audit entry records `unlinkedItemCount` 2, `unlinkedTrashedItemCount` 1 and `unlinkedTemplateCount` 1

#### Scenario: Newer rejection wins
- **WHEN** an item unlinked by rejecting identity A is later linked to identity B, and B is then rejected
- **THEN** reinstating A does not relink that item

### Requirement: Admin reinstatement relinks untouched links
When an Admin makes a `rejected` identity `active` through the status endpoint, the server SHALL relink each recorded item unchanged since the rejection: still unlinked, origin `unassigned`, awaiting review, with the rejection's assignment ID and the same source hash. A relinked item SHALL keep origin `automatic` or `template`, else get `manual`, and SHALL await review. A template SHALL relink only while unlinked with the same name. Records SHALL then be deleted, and an audit entry written.

#### Scenario: Reinstate after rejection
- **WHEN** an Admin rejects an identity with two automatic links and one trashed automatic link, then reinstates it
- **THEN** all three items point at it again with origin `automatic` and state NeedsReview
- **AND** the two live items have reason `legacy_unknown` and the trashed one has reason `unavailable`

#### Scenario: Item code changed in between
- **WHEN** a recorded item's item code is edited after the rejection and the Admin reinstates the identity
- **THEN** that item stays unlinked and the `RestoreRejectedLinks` audit entry counts it in `keptItemCount`

#### Scenario: Previously verified purchase
- **WHEN** a purchase verified by an approved mapping is unlinked by a rejection and the identity is reinstated
- **THEN** the item is relinked with origin `manual`, no mapping, state NeedsReview and no review evidence

#### Scenario: Renamed template
- **WHEN** a template unlinked by the rejection is renamed before the reinstatement
- **THEN** the template stays unlinked

### Requirement: A template name reinstates its own identity
Creating or updating an item template whose trimmed name matches a rejected identity's canonical name, ignoring case, SHALL make that identity active and write a `ReinstateForTemplate` audit entry. Only the template's own link SHALL come back. The items and other templates the rejection unlinked SHALL stay unlinked, and their records SHALL remain. A template that names a pending identity SHALL link to it and leave it pending.

#### Scenario: Template contradicts a rejection
- **WHEN** a user creates the template "Oat milk" and a rejected identity "OAT MILK" with 5 recorded items exists
- **THEN** the identity becomes active and the template links to it, and the 5 items stay unlinked

#### Scenario: Pending identity
- **WHEN** a user creates the template "Rye bread" and a pending identity "RYE BREAD" exists
- **THEN** the template links to it and the identity stays pending

### Requirement: Rename sets a display label only
`PATCH /api/normalized-descriptions/{id}/rename` SHALL set or clear the trimmed `displayLabel` and return the identity. It SHALL never change `canonicalName` or what resolves to the identity. A null label, or one equal to the canonical name in any case, SHALL leave no label. A whitespace-only label or one over 200 characters SHALL return 400. A display name another identity shows, in any case, SHALL return 409. An unknown ID SHALL return 404 with a `detail`.

#### Scenario: Rename
- **WHEN** an Admin renames "MILK 2% GAL" to "Milk"
- **THEN** the response has `displayName` "Milk" and `canonicalName` "MILK 2% GAL"

#### Scenario: Name taken
- **WHEN** an Admin renames an identity to "eggs" and another identity's canonical name is "EGGS" with no label
- **THEN** the server returns 409 with `detail` "Another normalized description already displays that name." and nothing changes

#### Scenario: Too long
- **WHEN** an Admin sends a label of 201 characters
- **THEN** the server returns 400 with `detail` "Display label cannot exceed 200 characters"

#### Scenario: Clear the label
- **WHEN** an Admin sends `displayLabel` null for "Milk", whose canonical name is "MILK 2% GAL"
- **THEN** the response has no `displayLabel` and `displayName` "MILK 2% GAL"

#### Scenario: Unknown identity
- **WHEN** an Admin renames an ID that does not exist
- **THEN** the server returns 404 with `detail` "Normalized description not found."

### Requirement: Merge two identities
`POST /api/normalized-descriptions/{id}/merge` with `discardId` SHALL move every item and template pointing at `discardId` to `{id}`, trashed ones included, and delete the discarded identity. Its mappings SHALL be redirected to `{id}` with a new revision, and its unfinished catalog operations SHALL stop with error code `target_changed`. A moved purchase with current verification SHALL stay verified; other moved items SHALL await review. A `Merge` audit entry SHALL be written on each identity.

#### Scenario: Merge a duplicate
- **WHEN** an Admin merges "Whole milk" (6 live items, 1 trashed) into "Milk"
- **THEN** the server returns 200 with `itemsRelinkedCount` 6, all 7 items point at "Milk", and "Whole milk" no longer exists

#### Scenario: Nothing to move
- **WHEN** an Admin merges an identity with no linked items
- **THEN** the server returns 200 with `itemsRelinkedCount` 0 and the identity is deleted

#### Scenario: Same ID twice
- **WHEN** an Admin sends a `discardId` equal to `{id}`
- **THEN** the server returns 400 with `detail` "keep id and discardId must differ"

#### Scenario: Stale discard ID
- **WHEN** an Admin merges an identity that another Admin already merged away
- **THEN** the server returns 404 with `detail` "Normalized description {id} not found."

#### Scenario: Changed during the merge
- **WHEN** either identity changes between the server's read and its write
- **THEN** the server returns 409 with code `merge_target_changed` and nothing moves

### Requirement: Split items into an identity
`POST /api/normalized-descriptions/{id}/split` with `receiptItemIds` and `canonicalName` SHALL move all the listed live items, or none, to one identity named by the trimmed name. An existing active identity with that canonical name, ignoring case, SHALL receive them; otherwise a new active identity SHALL be created. Each moved item SHALL become verified with reason `purchase_review`, origin `reviewed` and the calling Admin as reviewer. The response SHALL be the resulting identity.

#### Scenario: Split into a new identity
- **WHEN** an Admin splits 2 items out of "Milk" with the name "Oat milk" and no identity of that name exists
- **THEN** a new active identity "Oat milk" holds both items and both purchases are verified
- **AND** `Split` audit entries are written on "Oat milk" and on "Milk"

#### Scenario: Blank name
- **WHEN** an Admin sends `canonicalName` "  "
- **THEN** the server returns 400 with `detail` "canonicalName must not be empty"

#### Scenario: One unknown or trashed item
- **WHEN** one of three listed item IDs does not exist or is in the trash
- **THEN** the server returns a bodiless 404 and none of the items move

#### Scenario: Name of a rejected identity
- **WHEN** the chosen name matches a rejected identity's canonical name
- **THEN** the server returns 409 with code `split_target_changed` and nothing moves

#### Scenario: Name shown by another identity
- **WHEN** no identity has that canonical name but another identity displays it as its label
- **THEN** the server returns 409 with code `normalization_name_exists`

#### Scenario: Receipt changed during the split
- **WHEN** a selected item or its receipt changes between the server's read and its write
- **THEN** the server returns 409 with code `split_source_changed`

### Requirement: Link an identity to an item template
`POST /api/normalized-descriptions/{id}/link-template` with `itemTemplateId` SHALL point the template at its own identity and merge `{id}` into it when they differ. The template's own identity SHALL be the one it declares, when that exists and is not rejected, else the one whose canonical name matches the template's trimmed name, created as active when missing. The response SHALL carry the surviving `description`, `itemsRelinkedCount` and `merged`. An audit entry SHALL record the link.

#### Scenario: Consolidate into the template's identity
- **WHEN** an Admin links pending "GAL MILK" (3 items) to the template "Milk", whose identity is "Milk"
- **THEN** the response has `merged` true and `itemsRelinkedCount` 3, and "GAL MILK" is deleted

#### Scenario: Already the template's identity
- **WHEN** an Admin links "Milk" to the template "Milk"
- **THEN** the response has `merged` false and nothing is moved or deleted

#### Scenario: Rejected identity
- **WHEN** an Admin links a rejected identity, or a template whose own identity is rejected
- **THEN** the server returns 400 with a `detail` and nothing changes

#### Scenario: Missing template
- **WHEN** the template does not exist or is in the trash
- **THEN** the server returns 404 with `detail` "Item template not found."

#### Scenario: Template name already displayed
- **WHEN** the template has no identity and another identity already displays the template's name
- **THEN** the server returns 400 with a `detail` naming that name

### Requirement: Requeue pending identities
`GET /api/normalized-descriptions/requeue-pending/preview` SHALL report `pendingDescriptionCount`, `linkedItemCount` (live items) and `pendingFingerprint`, an order-independent digest of the pending IDs. `POST .../requeue-pending` with `expectedFingerprint` SHALL, in one transaction, delete every pending identity and unlink its items, trashed ones included. Unlinked items SHALL await review. Other identities SHALL be untouched. A `RequeuePending` audit entry SHALL be written.

#### Scenario: Requeue
- **WHEN** an Admin confirms a current preview of 3 pending identities with 10 live items
- **THEN** the server returns `deletedDescriptionCount` 3 and `unlinkedItemCount` 10

#### Scenario: Pending set changed
- **WHEN** an Admin previews 4 pending identities, another Admin approves one and a new one becomes pending, and the first Admin confirms
- **THEN** the server returns 409 and no identity is deleted

#### Scenario: Nothing pending
- **WHEN** no identity is pending and the Admin sends the empty set's fingerprint
- **THEN** the server returns 200 with both counts 0

#### Scenario: Blank fingerprint
- **WHEN** an Admin sends an empty `expectedFingerprint`
- **THEN** the server returns 400 with `detail` "expectedFingerprint must not be empty"

### Requirement: Promote consistent pending names
`GET /api/normalized-descriptions/promotions/preview` SHALL list qualifying pending identities with `minimumPurchases` (2), `nameCount`, `purchaseCount`, `fingerprint` and `names`. An identity SHALL qualify when it has at least 2 live purchases, none of its exact sources links to another identity, and no other canonical name has the same letters and digits in any case. `POST .../promotions` with `expectedFingerprint` SHALL make each one active, change no purchase and create no mapping.

#### Scenario: Shared source blocks promotion
- **WHEN** a pending identity has 3 purchases and one of their exact sources is also linked to another identity
- **THEN** it is not in the preview

#### Scenario: Same letters
- **WHEN** pending "MILK-2%" and active "Milk 2%" both exist
- **THEN** "MILK-2%" is not in the preview

#### Scenario: Promote
- **WHEN** an Admin confirms a current preview of 2 names covering 9 purchases
- **THEN** both identities become active and the response has a `promotionId`, `promotedCount` 2 and `purchaseCount` 9

#### Scenario: Eligible set changed
- **WHEN** the eligible set changed since the preview
- **THEN** the server returns 409 with `detail` "The set of names eligible for promotion changed since it was previewed. Nothing was promoted. Re-read the preview and try again."

### Requirement: Promotion history and undo
`GET /api/normalized-descriptions/promotions` SHALL return the 20 most recent promotions, newest first, with actor, counts and undo state. `POST .../promotions/{id}/undo` SHALL return each promoted identity to `pendingReview` while it is active, unchanged since the promotion, unmapped, and has no verified linked purchase (trashed included). Others SHALL stay active and count as kept. An unknown promotion SHALL return a bodiless 404, and an undone one 409.

#### Scenario: Partial undo
- **WHEN** an Admin undoes a promotion of 3 names, and one of them has since been renamed
- **THEN** 2 names return to review, the renamed one stays active, and the response has `restoredCount` 2 and `keptCount` 1

#### Scenario: Undo twice
- **WHEN** an Admin undoes the same promotion a second time
- **THEN** the server returns 409 with `detail` "This promotion was already undone."

### Requirement: Product candidates during receipt entry
`GET /api/receipt-items/normalization-candidates` with `location`, `description` and optional `itemCode` SHALL return active candidates retrieved and capped as `normalization-catalog` defines, each with `id`, `revision`, `canonicalName`, `displayLabel` and `channels`, and no approved examples. A candidate admitted only by semantic similarity SHALL rank after every other one. A caller who is not an enabled user SHALL receive 403 with code `receipt_entry_actor_required`.

#### Scenario: Blank description
- **WHEN** a user requests candidates with `description` "   "
- **THEN** the server returns 400 with code `invalid_source`

#### Scenario: Source too long
- **WHEN** a user requests candidates with a description over 2000 characters, a location over 1000 characters or an item code over 200 characters
- **THEN** the server returns 400 with code `invalid_source`

#### Scenario: Similarity-only candidate ranks last
- **WHEN** one candidate shares a whole word with the description and another is admitted only by semantic similarity
- **THEN** the word-sharing candidate comes first, including in the five shown inline

#### Scenario: Disabled caller
- **WHEN** a locked-out user requests candidates
- **THEN** the server returns 403 with code `receipt_entry_actor_required`

### Requirement: Product preview during receipt entry
`POST /api/receipt-items/normalization-preview` with a `source`, optional `query`, `offset` (default 0) and `limit` (default 20) SHALL return the `sourceFingerprint` and the remembered decision for that exact source, with no side effects. It SHALL report only an active mapping that excludes the source or targets an active identity. It SHALL page active identities as `candidates`: by display name without a query, else by relevance among names containing it.

#### Scenario: Remembered rule
- **WHEN** an active mapping sends "MILK 2%" at "Costco" to the active identity "Milk"
- **THEN** the preview reports that mapping's `mappingId` and `mappingRevision`, `targetName` "Milk" and `excluded` false

#### Scenario: Ambiguous source
- **WHEN** live items for "BREAD" at "Safeway" are linked to two different identities
- **THEN** the preview has `sourceAmbiguous` true and no mapping or target

#### Scenario: Mapping to an inactive identity
- **WHEN** the source's mapping targets an identity that is now pending
- **THEN** the preview reports no mapping

#### Scenario: Bad bounds
- **WHEN** a user requests a preview with `limit` 51, `offset` -1 or a query over 200 characters
- **THEN** the server returns 400 with code `invalid_preview_query`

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

### Requirement: Review outcome at save
Each saved item SHALL get one review state, `needsReview`, `verified` or `excluded`, independent of the identity's status. An explicit choice SHALL decide first. Without one, a usable active mapping for the exact source SHALL decide, with reason `approved_mapping` and its approver as reviewer; a source whose live items link to 2 or more identities has none. Otherwise the item SHALL await review. Live items awaiting review SHALL be registered as review work in the same transaction.

#### Scenario: Confirm a product
- **WHEN** a user saves an item with `confirmExisting` for "Milk"
- **THEN** the item links to "Milk" and is verified with reason `purchase_review`, origin `reviewed` and the user as reviewer

#### Scenario: Exclude a purchase
- **WHEN** a user saves an item with `exclude` and reason "Bag fee"
- **THEN** the item is excluded with reason `purchase_exclusion`, origin `purchase_excluded` and exclusion reason "Bag fee"

#### Scenario: Review later
- **WHEN** a user saves an item with `defer`
- **THEN** the item awaits review with reason `deferred`, and later automatic mapping reuse leaves it alone

#### Scenario: Old client, remembered source
- **WHEN** a client with no intent saves "MILK 2%" at "Costco", which has an active mapping to "Milk"
- **THEN** the item links to "Milk" and is verified with reason `approved_mapping`

#### Scenario: Remembered exclusion without a reason
- **WHEN** a client with no intent saves an item whose source has an exclusion mapping with no reason
- **THEN** the item is excluded with reason `approved_mapping` and exclusion reason "Approved source exclusion"

#### Scenario: Old client, unknown source
- **WHEN** a client with no intent saves an unlinked item whose source has no mapping
- **THEN** the item awaits review with reason `unknown_source`

#### Scenario: Earlier link kept
- **WHEN** a client with no intent re-decides an item that keeps an earlier link with an unchanged source and has no mapping
- **THEN** the item awaits review with reason `legacy_unknown`

#### Scenario: Trashed item
- **WHEN** an item, or its receipt, is in the trash and carries no current decision made by a person
- **THEN** the item awaits review with reason `unavailable`

#### Scenario: Price edit
- **WHEN** a user changes only the unit price of a verified purchase
- **THEN** the purchase stays verified

### Requirement: New product at save
A `confirmNew` intent SHALL create a new active identity named by the trimmed `newName` in the same transaction as the receipt. Rows in one save that name the same new product, ignoring case, SHALL share one identity. When any identity's canonical name or display label already equals the name, ignoring case, the save SHALL fail with 409, code `normalization_name_exists`, and extensions `normalizedDescriptionId` and `normalizedDescriptionStatus`.

#### Scenario: Name of a pending identity
- **WHEN** a user confirms the new product "Oat milk" and a pending identity "OAT MILK" exists
- **THEN** the server returns 409 with code `normalization_name_exists`, that identity's `normalizedDescriptionId` and `normalizedDescriptionStatus` "PendingReview"

#### Scenario: Two rows, one new product
- **WHEN** two rows in one receipt both confirm the new product "Oat milk"
- **THEN** one identity is created and both items link to it

### Requirement: Remember a source at save
A `confirmExisting`, `confirmNew` or `exclude` intent with `rememberSource` true SHALL create an active scoped mapping for the exact source, approved by the caller, in the same transaction. It SHALL never rewrite other purchases. A source that already has an active mapping with a different decision SHALL fail the save with 409 and code `normalization_mapping_conflict`. Conflicting history for the source SHALL fail it with 409 and code `normalization_source_ambiguous`.

#### Scenario: Remember a choice
- **WHEN** a user confirms "Milk" with `rememberSource` for "MILK 2%" at "Costco", which has no mapping
- **THEN** an active mapping from that source to "Milk" is created, approved by the user

#### Scenario: Existing rule disagrees
- **WHEN** the source already has an active mapping to "Cream" and the user remembers "Milk"
- **THEN** the server returns 409 with code `normalization_mapping_conflict`

#### Scenario: Mixed history
- **WHEN** a user remembers "Milk" for a source whose earlier items link to "Cream"
- **THEN** the server returns 409 with code `normalization_source_ambiguous` and nothing is saved

#### Scenario: Rows in one save disagree
- **WHEN** one row remembers "Milk" for a source and another row in the same save confirms "Cream" for it
- **THEN** the server returns 409 with code `normalization_source_ambiguous`

### Requirement: Source edits invalidate links
Changing an item's description SHALL clear its identity link. Changing an item's item code SHALL clear a link made by a mapping (origin `mapped` or `excluded`). Changing a receipt's location SHALL clear mapping-made links on its items. A cleared item SHALL be decided again by the save rules. A display-label change or a financial-only edit SHALL NOT invalidate review evidence.

#### Scenario: Description edited
- **WHEN** a user edits a verified purchase's description from "MILK 2%" to "MILK 1%" without an intent
- **THEN** the item is unlinked and awaits review

#### Scenario: Location edited
- **WHEN** a user changes a receipt's location from "Costco" to "Sam's Club" and one item was linked by a mapping
- **THEN** that item is unlinked and decided again against the mappings for "Sam's Club"

### Requirement: Review Queue tab
The page SHALL open on the Review Queue tab unless the `tab` parameter names another tab. The tab SHALL list pending identities, 50 per page by default, under a "Pending Review" count. Each row SHALL show the display name with Rename, "Seen as:" samples, template evidence, the nearest match, linked items and created date. Row actions SHALL be Approve, "Link to template…", "Merge into…", Split and Reject, each with a hint naming its consequence. Approve SHALL act at once; Reject SHALL ask first.

#### Scenario: Approve from the queue
- **WHEN** an Admin clicks Approve on a pending row
- **THEN** the client sends the row's status as `expectedStatus` and shows "Approved — nothing was moved, and its spending is no longer reported as unreviewed"

#### Scenario: Reject confirmation
- **WHEN** an Admin clicks Reject on a row with 3 linked items
- **THEN** a dialog says 3 receipt items will become unnormalized and report under "(Not Normalized)", and Reject confirms it

#### Scenario: Search
- **WHEN** an Admin searches the queue for text no pending identity contains
- **THEN** the `reviewQ` parameter holds the text and the tab shows "No pending identities match this search."

#### Scenario: Linked from a failed save
- **WHEN** an Admin opens `?tab=review&reviewTarget={id}` for an identity that is now active
- **THEN** the tab says the identity is Active and suggests returning to the source catalog

#### Scenario: Empty queue
- **WHEN** no identity is pending
- **THEN** the tab shows "Review Queue Empty"

### Requirement: Registry tab
The Registry tab SHALL list active identities, 50 per page by default, with a debounced server-side search that returns to the first page. Each row SHALL show the display name with Rename, samples, template evidence, linked items, last seen and created date. Row actions SHALL be "Merge into…", Split and "Send back to review", which asks first and says nothing is unlinked. The page SHALL offer no control to reinstate a rejected identity.

#### Scenario: Send back to review
- **WHEN** an Admin confirms "Send back to review" on an active row with 3 items
- **THEN** the client sends `expectedStatus` `active` and `status` `pendingReview`, and the row leaves the registry

#### Scenario: No match
- **WHEN** an Admin searches the registry for text no active identity contains
- **THEN** the tab shows "No active entries match your search."

### Requirement: Merge, split and link dialogs
The merge dialog SHALL search active and pending identities, 50 at a time, excluding the source row, and SHALL mark pending targets "Pending review". It SHALL enable Merge only for a target in settled, current results. The split dialog SHALL page the row's linked items 50 at a time and prefill the name from the first selected item until the Admin edits it. The link dialog SHALL search item templates, 100 at a time, and say whether the row will be consolidated and deleted or only linked.

#### Scenario: More matches than shown
- **WHEN** a merge search matches 80 identities
- **THEN** the dialog says "Showing 50 of 80 matching entries — refine your search to narrow it down."

#### Scenario: Merge success
- **WHEN** a merge re-links 4 items
- **THEN** the client shows "Merged — 4 items re-linked"

#### Scenario: Selected split item disappears
- **WHEN** a selected item is no longer on its page after a refetch
- **THEN** Split is disabled and the dialog offers "Clear selection"

#### Scenario: Link without consolidation
- **WHEN** the link response has `merged` false
- **THEN** the client shows "Linked to the template — nothing was moved or deleted"

### Requirement: Maintenance tab
The Maintenance tab SHALL show the "Promote Consistent Pending Names" and "Requeue Pending Descriptions" cards. Each SHALL show its preview counts, disable its button when the count is 0, and ask for confirmation, sending the previewed fingerprint. After a 409, the client SHALL reload that preview. The promotion card SHALL list past promotions with Undo, or with the undone counts.

#### Scenario: Nothing to requeue
- **WHEN** no identity is pending
- **THEN** the requeue card shows "No pending descriptions to requeue." and its button is disabled

#### Scenario: Stale promotion
- **WHEN** the promotion request returns 409
- **THEN** the dialog closes and the promotion preview reloads

#### Scenario: Undone promotion
- **WHEN** a listed promotion was undone with 2 restored and 1 kept
- **THEN** its row shows "Undone: 2 returned to review, 1 kept" and no Undo button

### Requirement: Product chooser in receipt entry
When an item row has a location and a description, the receipt form SHALL show a product control. It SHALL stage a `knownSource` choice when the preview has a usable remembered rule, unless the purchase is already verified or excluded. The "Choose a product" dialog SHALL offer suggested products, a search of all names, "New product and use it", "Exclude from product grouping" and "Review later". A staged choice SHALL be dropped when the row's location, description or item code changes.

#### Scenario: Remembered rule
- **WHEN** a user enters a description whose source has a remembered rule to "Milk"
- **THEN** the row shows "Recognized: Milk" without the user opening the dialog

#### Scenario: Suggestions
- **WHEN** the candidates endpoint returns 8 products
- **THEN** the dialog shows 5 with their evidence labels and a "More products (3)" toggle

#### Scenario: Search pages
- **WHEN** a user searches all product names
- **THEN** results come 10 per page with "Previous products" and "Next products"

#### Scenario: Ambiguous source
- **WHEN** the preview reports `sourceAmbiguous` true
- **THEN** the "Remember this exact description" checkbox is disabled and the dialog says the choice is for this purchase only

#### Scenario: Inline product suggestions
- **WHEN** a user types a description on the new receipt form
- **THEN** the description suggestions include at most 5 products marked "Product", of which at most 2 only have the `semantic` channel

### Requirement: Save errors keep the draft
When a receipt or item save fails, the form SHALL keep the draft and show the server's `detail`, or "The receipt could not be saved. Your draft is still here." when there is none. A 409 SHALL add advice to refresh product choices or choose Review later. A problem that names a pending identity SHALL add a link to it in the Review Queue.

#### Scenario: Pending name collision
- **WHEN** a save returns 409 `normalization_name_exists` with a pending `normalizedDescriptionId`
- **THEN** the form shows "Review the existing pending product in a new tab", linking to `/admin/normalized-descriptions?tab=review&reviewTarget={id}`

### Requirement: A purchase exclusion needs no reason
An `exclude` intent without a nonblank `reason` SHALL be accepted. The purchase SHALL record "Excluded from product grouping" as its exclusion reason, and so SHALL a mapping it remembers with `rememberSource`. A reason that is given SHALL be kept.

#### Scenario: Excluded from the product chooser
- **WHEN** a user clicks "Exclude from product grouping" in receipt entry and saves, sending `exclude` with no `reason`
- **THEN** the receipt saves and the item is `Excluded` with reason "Excluded from product grouping"
