# normalization-catalog Specification

## Purpose

Defines the normalization catalog: the Admin workspace for reviewing each distinct store description once. It covers the exact source key, the source list, coverage counts, the candidate shortlist, the global display-label review, reading a source's mapping history, and the Catalog tab's source pages. Previewing, approving, cancelling, resuming and undoing historical operations, revoking mappings, and the workers that apply mappings belong to `normalization-catalog-operations`. The product identities themselves (creation at save, merge, status, rename) belong to `normalized-descriptions`. ChatGPT suggestion runs belong to `normalization-ai`. Outstanding purchase review belongs to `normalization-review-inbox`.

## Requirements

### Requirement: Administrator access
Every route under `/api/normalization-catalog` SHALL require the Admin role. An anonymous caller SHALL receive 401 and a signed-in non-Admin SHALL receive 403. The service SHALL also require an enabled Admin account; a locked-out Admin SHALL receive 403 with code `admin_required`. The acting user SHALL always be the signed-in caller, never a value from the body.

#### Scenario: Ordinary user
- **WHEN** a signed-in User calls `GET /api/normalization-catalog/coverage`
- **THEN** the server returns 403 and does not reach the catalog

#### Scenario: Anonymous caller
- **WHEN** an unauthenticated caller calls `GET /api/normalization-catalog/sources`
- **THEN** the server returns 401

### Requirement: Error shape
A reasoned catalog rejection SHALL be an RFC 9457 problem document with the reason in `detail`. A 403 and a 409 SHALL also carry the machine `code`, and a 409 SHALL carry any extension members. A 400 and a 404 SHALL carry only `detail`.

#### Scenario: Conflict carries code and extensions
- **WHEN** a catalog request is rejected with 409
- **THEN** the body is `application/problem+json` with `detail`, `code` and any extension members such as `normalizedDescriptionId`

#### Scenario: Bad request carries only the reason
- **WHEN** a catalog request is rejected with 400
- **THEN** the body has `detail` and no `code`

### Requirement: Exact source key
A source SHALL be identified by the receipt location, the item description and an optional item code, each with outer U+0020 spaces trimmed. A code that is empty after trimming SHALL mean "no code". Case, tabs, non-breaking spaces and other Unicode characters SHALL stay significant.

#### Scenario: Padded source matches
- **WHEN** a purchase has location " Store A ", description " BF FRANKS 8CT " and code " 123 "
- **THEN** it belongs to the source "Store A" / "BF FRANKS 8CT" / "123"

#### Scenario: Different case is a different source
- **WHEN** one purchase reads "BF FRANKS 8CT" and another reads "bf franks 8ct" at the same store
- **THEN** they are two sources, and a mapping for one never applies to the other

#### Scenario: Tab in the code
- **WHEN** a purchase's item code is "123\t"
- **THEN** it is not part of the source with code "123"

### Requirement: Source key limits
A source named in a request SHALL have a description of 1 to 2000 characters, a location of at most 1000 and a code of at most 200, after trimming. Any other source SHALL be refused with 400 and the `detail` "Select a valid nonempty source description."

#### Scenario: Blank description
- **WHEN** a request for candidates names a source whose description is only spaces
- **THEN** the server returns 400

#### Scenario: Long item code
- **WHEN** a preview names a source with a 201-character item code
- **THEN** the server returns 400

### Requirement: Source list
`GET /api/normalization-catalog/sources` SHALL list distinct sources of live purchases on live receipts, skipping blank descriptions. It SHALL accept `q` (matched against the description, ignoring case), `disposition` (default `needs-review`), `offset` (default 0) and `limit` (default 25). Rows SHALL be ordered by description, then location, then code. The response SHALL carry `total` and `items`.

#### Scenario: Default view
- **WHEN** an Admin calls the list with no parameters
- **THEN** at most 25 sources are returned, each with at least one purchase that needs a catalog decision

#### Scenario: Search
- **WHEN** an Admin passes `q=franks`
- **THEN** only sources whose description contains "franks" in any case are returned

### Requirement: Source list paging validation
The source list SHALL accept only `disposition` values `all`, `needs-review`, `mapped`, `protected` and `excluded`, an `offset` of at least 0 and a `limit` from 1 to 200. Anything else SHALL return 400 with a `detail`; the reason code is not sent.

#### Scenario: Invalid disposition
- **WHEN** an Admin passes `disposition=pending`
- **THEN** the server returns 400

#### Scenario: Page too large
- **WHEN** an Admin passes `limit=201`
- **THEN** the server returns 400

### Requirement: Source row counts
Each source row SHALL report `itemCount`, `unassignedCount`, `automaticCount`, `legacyUnknownCount`, `revisableCount` and `protectedCount`. A purchase linked to a Rejected product, or whose description equals a Rejected canonical name ignoring case, SHALL count as blocked. A purchase still owned by a revoked mapping SHALL count as revisable. `protectedCount` SHALL be blocked plus mapped plus excluded purchases. `mappingId` SHALL be the source's active mapping, if any.

#### Scenario: Revoked mapping makes purchases revisable
- **WHEN** a source's mapping is revoked while its purchases keep the mapped link
- **THEN** those purchases count in `revisableCount`

#### Scenario: Rejected name blocks
- **WHEN** a purchase's description matches a Rejected product's canonical name
- **THEN** it counts in `protectedCount`

### Requirement: Source list filters
The `needs-review` filter SHALL keep sources whose unassigned, automatic, unknown-legacy and revisable counts sum above 0. The `mapped`, `protected` and `excluded` filters SHALL keep sources with at least one mapped, blocked or excluded purchase. The `all` filter SHALL keep every source.

#### Scenario: Revisable source needs review
- **WHEN** every purchase of a source is owned by a revoked mapping
- **THEN** the source appears under `needs-review`

#### Scenario: Fully mapped source
- **WHEN** every purchase of a source was verified by an active mapping
- **THEN** the source appears under `mapped` and not under `needs-review`

### Requirement: Linked identities on a source row
Each source row SHALL report `linkedTargetCount`, the number of distinct products its live purchases link to. It SHALL list at most 5 of them in `linkedTargets`, ordered by display name then id. Each entry SHALL carry `id`, `name` (display label, else canonical name) and `status` (`active`, `pendingReview` or `rejected`).

#### Scenario: Seven identities
- **WHEN** a source's purchases link to 7 different products
- **THEN** `linkedTargetCount` is 7 and `linkedTargets` lists 5 of them

#### Scenario: Pending identity shown
- **WHEN** one linked product is PendingReview
- **THEN** its entry has status `pendingReview`

### Requirement: Coverage buckets
`GET /api/normalization-catalog/coverage` SHALL put each live purchase on a live receipt in one bucket, checked in this order: `protected` (Rejected link or name), `revisable` (revoked-mapping owned), then, while it needs review, `legacyUnknown` (linked), `automatic` or `unassigned`, and once decided `mapped`, `excluded` or `reviewed`. `totalItems` SHALL be the sum of the buckets.

#### Scenario: Linked but never reviewed
- **WHEN** a purchase is linked to a product but its review state is NeedsReview
- **THEN** it counts in `legacyUnknown`, not in `reviewed`

#### Scenario: Rejected wins
- **WHEN** an unassigned purchase's description equals a Rejected product's canonical name
- **THEN** it counts in `protected`, not in `unassigned`

### Requirement: Coverage review totals
Coverage SHALL also return `verifiedItems`, `excludedItems` and `pendingItems` by review state, `pendingSources` (distinct sources with a purchase needing review) and `oldestUnresolvedAt` (the earliest outstanding review-work time, or null).

#### Scenario: No outstanding work
- **WHEN** no purchase needs review
- **THEN** `pendingItems` is 0 and `oldestUnresolvedAt` is null

### Requirement: Candidate channels
`GET /api/normalization-catalog/candidates` SHALL take `location`, `description` and optional `itemCode`, and return at most 20 Active products. Each SHALL be found by one or more channels: `exact` (canonical or display name equals the description, ignoring case), `approved_example` (an active, non-exclusion mapping with this description points to it), `lexical` (the canonical or display name contains a word of the description, ignoring case) or `semantic` (nearest names by embedding).

#### Scenario: Non-active product hidden
- **WHEN** a PendingReview product's name equals the description
- **THEN** it is not among the candidates

#### Scenario: Approved example from another store
- **WHEN** a mapping at another store maps the same description to "Beef franks"
- **THEN** "Beef franks" is a candidate with channel `approved_example`

### Requirement: Candidate order and fields
Candidates SHALL be ordered as up to 2 exact, up to 4 approved, up to 8 closest semantic, then the rest by the number of description words the name contains as whole words. Each SHALL carry `id`, `revision`, `canonicalName`, `displayLabel`, `channels` and up to 3 `approvedExamples` in alphabetical order. Similarity scores SHALL never be returned. When embeddings are unavailable the semantic channel SHALL be skipped without failing the request.

#### Scenario: Embedding model down
- **WHEN** the embedding service throws while the shortlist is built
- **THEN** the server still returns 200 with exact, approved and lexical candidates

#### Scenario: Close neighbour kept
- **WHEN** many alphabetically earlier names match one word and a semantic neighbour is the closest product
- **THEN** the closest semantic neighbour is still within the 20 results

#### Scenario: More words rank higher
- **WHEN** one name matches every word of the description and another matches one word
- **THEN** the name matching every word is listed first among lexical candidates

### Requirement: Mapping history
`GET /api/normalization-catalog/mappings` SHALL take `location`, `description` and optional `itemCode`. It SHALL return every mapping for that exact source, newest approval first. Each SHALL carry `id`, `revision`, `source`, `targetId`, `targetName` (null for an exclusion), `state` (`active` or `revoked`) and `approvedAt`.

#### Scenario: No mapping yet
- **WHEN** an Admin reads mappings for a source that was never approved
- **THEN** the server returns 200 with an empty list

#### Scenario: Revoked then replaced
- **WHEN** a source's first mapping was revoked and a second approved
- **THEN** the list shows the active mapping first and the revoked one second

### Requirement: Display label preview
`POST /api/normalization-catalog/targets/{id}/preview-label` SHALL take `displayLabel` and save nothing. It SHALL return `targetId`, `targetRevision`, `canonicalName`, `currentDisplayLabel`, `proposedDisplayLabel` and `affectedItemCount`, the number of live purchases linked to the product. A label equal to the canonical name ignoring case, or null, SHALL be proposed as null, which clears the label.

#### Scenario: Global impact
- **WHEN** an Admin previews "Beef franks, 8 count" for a product used by 3 purchases at two stores
- **THEN** `affectedItemCount` is 3 and the stored label is unchanged

#### Scenario: Label equals canonical name
- **WHEN** an Admin previews "bf franks 8ct" for the product "BF FRANKS 8CT"
- **THEN** `proposedDisplayLabel` is null

### Requirement: Display label rejections
Both label routes SHALL return 404 for a missing product and 409 `target_changed` for a product that is not Active. A whitespace-only label or one over 200 characters SHALL return 400. A label another product already displays SHALL return 409 `display_name_taken`.

#### Scenario: Rejected product
- **WHEN** an Admin previews a label for a Rejected product
- **THEN** the server returns 409 `target_changed`

#### Scenario: Name already displayed
- **WHEN** the label equals another product's display name
- **THEN** the server returns 409 `display_name_taken`

### Requirement: Display label approval
`POST .../approve-label` SHALL take `displayLabel`, `expectedTargetRevision`, `expectedAffectedItemCount` and optional suggestion references. A changed revision SHALL return 409 `target_changed` and a changed purchase count 409 `label_impact_changed`. Approval SHALL change only the display label, never links, mappings or purchase facts. A cited label proposal SHALL be marked `applied` or `overridden`.

#### Scenario: Count changed before approval
- **WHEN** another purchase links to the product between preview and approval
- **THEN** approval returns 409 `label_impact_changed` and the label is unchanged

#### Scenario: Approved label
- **WHEN** an Admin approves the previewed label
- **THEN** the product displays the new label, keeps its canonical name and status, and no purchase gets an audit entry

### Requirement: Catalog tab
The Normalized Descriptions page SHALL show a Catalog tab to Admins only (`?tab=catalog`). It SHALL show the review inbox (see `normalization-review-inbox`), coverage counts, the source list and recent operations (see `normalization-catalog-operations` for the operation panel). Loading and failed reads SHALL show a status or a retryable error.

#### Scenario: Coverage fails
- **WHEN** the coverage request fails
- **THEN** the tab shows "Catalog coverage could not be loaded." with a retry

#### Scenario: No operations
- **WHEN** no operation exists
- **THEN** the history says "No historical operations yet."

### Requirement: Source list panel
The source list SHALL offer a search, a Show filter (Needs review, All sources, Mapped, Protected, Excluded) and server paging. Each row SHALL show its linked identities with status, a "Review pending identity" link for a PendingReview one, and a Review button. Arriving with a `catalogSource` parameter SHALL search that description under All sources.

#### Scenario: Returning from the review queue
- **WHEN** an Admin opens `/admin/normalized-descriptions?tab=catalog&catalogSource=...`
- **THEN** the source list searches that description under All sources and says which source the Admin returned to

#### Scenario: Pending identity link
- **WHEN** a row lists a PendingReview identity
- **THEN** it links to the review queue for that exact identity, carrying the source

### Requirement: Source review form
Opening a source SHALL show its location and item code, the candidate shortlist, a search for other existing names, a new-name field (200 characters), an exclusion checkbox and an "Include older assignments whose review history is unknown" checkbox. "Preview historical changes" SHALL stay disabled until a candidate, a name or exclusion is chosen. A successful preview SHALL open the operation panel (see `normalization-catalog-operations`).

#### Scenario: Preview from a candidate
- **WHEN** an Admin picks a candidate and chooses "Preview historical changes"
- **THEN** the client sends that target with its seen revision and opens the new operation

#### Scenario: Nothing chosen
- **WHEN** an Admin opens a source and picks nothing
- **THEN** "Preview historical changes" is disabled

### Requirement: Source review safeguards
A picked candidate SHALL be sent with the revision the Admin saw. A newer revision SHALL be offered with "Use current candidate details", never adopted silently. Resending the same decision SHALL reuse its request id. A pending-identity conflict SHALL show "Review this pending identity". Revoking a saved mapping SHALL need a confirm step before the revoke request (see `normalization-catalog-operations`) is sent.

#### Scenario: Target changed while reviewing
- **WHEN** the shortlist refetches with a newer revision for the picked candidate
- **THEN** the form keeps the old revision and shows "Use current candidate details"

#### Scenario: Revoke needs confirmation
- **WHEN** an Admin chooses "Revoke future reuse"
- **THEN** nothing is sent until they choose "Confirm revoke", which sends the mapping's revision

### Requirement: Label change notifications
After a display label approval commits, the server SHALL publish toast-suppressed realtime updates for purchases and normalized descriptions (see `realtime-updates`).

#### Scenario: Label approval refreshes other views
- **WHEN** an Admin approves a display label
- **THEN** connected clients are told purchases and normalized descriptions changed, without a toast
