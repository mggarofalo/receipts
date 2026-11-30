# Purchase normalization review state

A purchase's review is one value, `Domain.NormalizedDescriptions.NormalizationReview`. It carries the state and exactly
the evidence that state allows, so a combination such as "Verified with an exclusion reason" or "NeedsReview with a
decision id" cannot be built.

| Case | Carries | Stored reason |
|---|---|---|
| `NeedsReview(reason)` | A pending reason (or none). No evidence. | the pending reason |
| `Verified(targetId, evidence)` | The confirmed product and the evidence | `purchase_review`, or `approved_mapping` when the evidence names a mapping revision |
| `Excluded(exclusionReason, evidence)` | The exclusion reason and the evidence; no product | `purchase_exclusion`, or `approved_mapping` |

`ReviewEvidence` is the decision id (equal to the item's assignment id while the decision still describes it), the
reviewed source hash, the reviewer, the review time and, for a mapping decision, the mapping revision. A null mapping
revision means the user decided this purchase, so the decision does not depend on a mapping staying current. The
decided reason is derived from that, never set separately.

## One writer

`ReceiptItemEntity` stores the value in nine columns (`NormalizationReviewState`, `NormalizationReviewReason`,
`NormalizationExclusionReason`, `NormalizationReviewDecisionId`, `ReviewedTargetId`, `ReviewedSourceHash`,
`ReviewedBy`, `ReviewedAt`, `ReviewMappingRevision`). They are init-only, so persistence and read projections can
hydrate them. After construction `ReceiptItemEntity.RecordReview(NormalizationReview)` is the only way to change them,
and it writes all nine every time. `RequireReview(reason)` is `RecordReview(new NeedsReview(reason))`.

`ReceiptItemEntity.NormalizationReview` reads the columns back through `NormalizationReview.FromStored`. A NeedsReview row
ignores leftover evidence columns, because NeedsReview evidence is never trusted (see the SQL guards below). A decided
row that is incomplete, or whose columns disagree with its reason, is corrupt and fails fast. "Blank" text is defined once,
by `ReviewText.IsBlank` (empty or only ASCII whitespace), and the database check constraint uses the same definition,
so any row the database accepts reads back.

An exclusion's reason is the choice's own reason, else the deciding mapping's, else `Approved source exclusion`. A blank
reason counts as none, so a known-source choice sent with `reason: ""` keeps the mapping's reason
(`ApplicationDbContext.ExclusionReasonFor`).

The writers that call `RecordReview`:

- the receipt save adapter, `ApplicationDbContext.PrepareReceiptNormalizationAsync` (every intent, mapping decision,
  trash, restore and legacy path);
- the split/relink review, `ApplicationDbContext.RecordReviewedAssignmentsAsync`;
- the merge transfer in `NormalizedDescriptionService`, which re-issues a current Verified review for the kept product;
- backup restore, `PortableCatalogArchive.ImportReviewEvidence` (through `PortableCatalogArchive.ToReview`) and
  consolidation.

## Vocabularies

`NormalizationReviewReason` and `NormalizationOrigin` (`Domain.NormalizedDescriptions.NormalizationVocabulary`) are
enums stored, archived, audited and sent over the API as their snake_case wire names, the same strings the columns
held before. EF value converters and a JSON converter read them back strictly: an unknown name fails. The database
check constraints `CK_ReceiptItems_NormalizationReviewState`, `CK_ReceiptItems_NormalizationReviewReason`,
`CK_ReceiptItems_NormalizationOrigin` and `CK_NormalizationCatalogMembers_PreviousOrigin` are built from the same
lists.

The origin is provenance for the current product link, not review evidence. It is still written by the assignment
paths (save adapter, resolver, catalog apply and undo, template hints, backup import).

## Where C# and SQL both encode the downgrade rule

The PostgreSQL triggers from `20261020210822_GuardReceiptNormalizationEvidence` also move items to NeedsReview, for
writes the save adapter did not prepare (`matching.review_item_prepared`). The rule is duplicated on purpose: the
triggers defend direct SQL, and the adapter is the normal path. Only downgrades are duplicated. No trigger can make an
item Verified or Excluded.

| Trigger function | Fires on | Writes reason | Clears |
|---|---|---|---|
| `guard_receipt_review_evidence` | an unprepared item insert, or an update of its source, link, assignment or evidence | `source_changed`, or `unavailable` when trashed | decision id, reviewed target, reviewed source hash, mapping revision, source hash |
| `invalidate_catalog_location` | a receipt location or trash change | `source_changed` or `unavailable` | the same |
| `invalidate_mapping_review_evidence` | a mapping change or delete, for `approved_mapping` items | `mapping_changed` | decision id, reviewed source hash, reviewed target, mapping revision |
| `invalidate_target_review_evidence` | a product leaving Active, for Verified items | `target_changed` | the same |

The C# writer clears all nine evidence columns. The triggers leave `NormalizationExclusionReason`, `ReviewedBy` and
`ReviewedAt` behind (RECEIPTS-1188). That is why `FromStored` ignores evidence on NeedsReview rows instead of rejecting
them. When the triggers clear the same set, that tolerance can go.

When you change the downgrade rule, change both places: `RecordReview`/`NormalizationReview` in C#, and the four
trigger functions in a migration. The reasons the triggers write must stay in `NormalizationReviewReason`, or the
reason check constraint will reject the trigger's write.
