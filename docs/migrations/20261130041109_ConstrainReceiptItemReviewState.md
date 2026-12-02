# Migration: ConstrainReceiptItemReviewState (RECEIPTS-1171)

**Migration id:** `20261130041109_ConstrainReceiptItemReviewState`
**Date:** 2026-11-30

Take a portable backup before deploying this migration.

## What it does

Purchase review state, reason and origin become one value type with constrained vocabularies in C#
([normalization-review-state.md](../normalization-review-state.md)). This migration makes the database enforce the same
rules, so direct SQL cannot store a combination the application can no longer represent.

It first repairs rows that older code could leave behind, then adds five check constraints to `receipts."ReceiptItems"`
and one to `matching."NormalizationCatalogMembers"`.

### Repairs (run before the constraints)

| Rows | Change | Why they can exist |
|---|---|---|
| Verified with an exclusion reason | clear the exclusion reason | split/relink of an excluded purchase kept the reason before the stale-evidence fix |
| Verified or Excluded with incomplete or contradictory evidence: a missing reason, a missing or blank reviewer or source, a blank exclusion reason on Excluded, an all-zero id | move to NeedsReview, clearing exclusion reason, reviewer and review time | not expected; incomplete evidence was never trusted |
| NeedsReview whose reason is a decision authority (`purchase_review`, `purchase_exclusion`, `approved_mapping`) | clear the reason | not expected |

The last two updates fire the existing review-evidence guard, because they change guarded columns outside a prepared
save. The guard writes the reason `source_changed` (or `unavailable` for trashed rows), clears the rest of the evidence
and the source hash, and the review-work trigger registers the purchase for review. This is the guard's normal downgrade.

### Constraints

| Constraint | Rule |
|---|---|
| `CK_ReceiptItems_NormalizationReviewState` | `NeedsReview`, `Verified` or `Excluded` |
| `CK_ReceiptItems_NormalizationReviewReason` | null or a `NormalizationReviewReason` wire name |
| `CK_ReceiptItems_NormalizationOrigin` | a `NormalizationOrigin` wire name |
| `CK_ReceiptItems_ReviewEvidence` | NeedsReview carries only a pending reason (or none); Verified carries a product and no exclusion reason; Excluded carries an exclusion reason and no product; a decided row has a reason, a non-empty decision id, a non-blank reviewed source and reviewer, a review time, and a reason matching its authority (`approved_mapping` exactly when a non-empty mapping revision is recorded); a Verified product id and an Excluded exclusion reason must be non-empty and non-blank. "Blank" is `ReviewText.IsBlank`: empty or only space, tab, LF, CR, VT or FF, the characters the constraint passes to `btrim`. The constraint matches the application's reader exactly, so a row the database accepts always reads back |
| `CK_NormalizationCatalogMembers_PreviousOrigin` | a `NormalizationOrigin` wire name |

The migration and backup restore treat a NeedsReview row whose reason is a decision authority differently. The
migration clears the reason, the evidence guard then writes `source_changed`, and the purchase is registered for
review. Restoring such a row from an archive gives `NeedsReview` with no reason (`PortableCatalogArchive.ToReview`),
because restore is a prepared write that the guard does not rewrite. Both leave the purchase awaiting review.

NeedsReview rows may still carry leftover evidence columns: the SQL guards do not clear the exclusion reason, reviewer
or review time when they downgrade. The application ignores those columns on NeedsReview rows.
[20261201232526_ClearNeedsReviewEvidence](20261201232526_ClearNeedsReviewEvidence.md) later clears them and forbids them.

Backups keep their format.

## Before deploying

Run against a restored copy of production. The first three count the rows the repairs will change; expect 0, and
look at any row they find. The last two list every stored reason and origin; a value outside the vocabularies fails
the migration and needs a look first.

```sql
SELECT count(*) FROM receipts."ReceiptItems" WHERE "NormalizationReviewState" = 'Verified' AND "NormalizationExclusionReason" IS NOT NULL;
SELECT count(*) FROM receipts."ReceiptItems" WHERE "NormalizationReviewState" <> 'NeedsReview' AND NOT (<the CK_ReceiptItems_ReviewEvidence rule>);
SELECT count(*) FROM receipts."ReceiptItems" WHERE "NormalizationReviewState" = 'NeedsReview' AND "NormalizationReviewReason" IN ('purchase_review','purchase_exclusion','approved_mapping');
SELECT "NormalizationReviewReason", count(*) FROM receipts."ReceiptItems" GROUP BY 1;
SELECT "NormalizationOrigin", count(*) FROM receipts."ReceiptItems" GROUP BY 1;
```

## Rolling back

`Down` drops the constraints. The repairs are not undone; the cleared values were never trusted evidence. The previous
application reads every repaired row.
