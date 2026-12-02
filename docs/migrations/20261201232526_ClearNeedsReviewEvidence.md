# Migration: ClearNeedsReviewEvidence

**Migration id:** `20261201232526_ClearNeedsReviewEvidence`
**Date:** 2026-12-01

Take a portable backup before deploying this migration.

## What it does

A purchase awaiting review carries no review evidence
([normalization-review-state.md](../normalization-review-state.md)). The C# writer (`ReceiptItemEntity.RequireReview`)
and backup restore already clear all of it. The SQL downgrade triggers did not: they left the exclusion reason, the
reviewer and the review time behind, and the API returns the exclusion reason. This migration closes that gap in three
steps, in this order.

1. **Triggers.** `matching.guard_receipt_review_evidence`, `matching.invalidate_catalog_location`,
   `matching.invalidate_mapping_review_evidence` and `matching.invalidate_target_review_evidence` now clear all seven
   evidence columns: exclusion reason, decision id, reviewed target, reviewed source hash, reviewer, review time and
   mapping revision. The guard also treats a direct change of the exclusion reason as an evidence change, as it already
   did for the reviewer and review time. The reasons each trigger writes are unchanged.
2. **Existing rows.** Every NeedsReview row with any evidence column set has those columns cleared. The rows are marked
   prepared for the migration's transaction (as a save does), so the guard does not rewrite them: the pending reason
   and the source hash stay, and the review-work row keeps its age.
   Like any update of a purchase, the clear gives each touched row a new `NormalizationRevision`, so an AI proposal
   pending for one of them is re-proposed.
3. **Constraint.** `CK_ReceiptItems_ReviewEvidence` is replaced. Its NeedsReview branch now also requires all seven
   evidence columns to be null. The decided branches are unchanged.

`NormalizationReview.FromStored` now rejects a NeedsReview row with evidence instead of ignoring it.

Backups keep their format. Restore already drops NeedsReview evidence (`PortableCatalogArchive.ToReview`).

## Before deploying

Run against a restored copy of production. It counts the rows step 2 will change; any number is fine, and only the
evidence columns of those rows change.

```sql
SELECT count(*) FROM receipts."ReceiptItems"
WHERE "NormalizationReviewState" = 'NeedsReview'
  AND ("NormalizationExclusionReason" IS NOT NULL OR "NormalizationReviewDecisionId" IS NOT NULL OR "ReviewedTargetId" IS NOT NULL
    OR "ReviewedSourceHash" IS NOT NULL OR "ReviewedBy" IS NOT NULL OR "ReviewedAt" IS NOT NULL OR "ReviewMappingRevision" IS NOT NULL);
```

## Rolling back

`Down` restores the previous constraint and the previous trigger bodies. The cleared columns are not restored; NeedsReview
evidence was never trusted, and the previous application ignores it.
