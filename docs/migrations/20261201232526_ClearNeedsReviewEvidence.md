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

## Deploy order

The new application rejects a NeedsReview row with leftover evidence (`NormalizationReview.FromStored` throws), so this
migration must run before the new API serves requests. The release flow already guarantees that:
`docker-entrypoint.sh` runs under `set -e` and starts `tools/DbMigrator/DbMigrator.dll` before the seeder and the API,
so a failed migration stops the container instead of starting the API on an unmigrated database.

## Rolling back

`Down` restores the previous constraint and the previous trigger bodies. The cleared columns are not restored; NeedsReview
evidence was never trusted, and the previous application ignores it.

`scripts/rollback.cs` does not run `Down`. It only re-pulls and restarts the `app` service with an older `IMAGE_TAG`
(`docker compose pull app`, then `docker compose up -d app`). The older image's DbMigrator migrates forward only and
leaves a newer schema as it is. So after `rollback.cs` alone, the database keeps the stricter
`CK_ReceiptItems_ReviewEvidence`, and the older application can fail on it. Its save adapter writes only the review
columns it changed. In a product merge, the mapping trigger downgrades a purchase earlier in the same save, so the older
code leaves NeedsReview with evidence, and the constraint rejects the merge.

Neither half on its own is safe. Older code on the stricter constraint fails as above. The older triggers under this
release's code recreate leftover evidence, which this release's reader rejects. Roll back in this order:

1. Stop the app: `docker compose stop app`.
2. Run this migration's `Down`. DbMigrator takes no target migration, so generate the SQL from this release's source tag
   and apply it in the database container:

   ```bash
   dotnet ef migrations script 20261201232526_ClearNeedsReviewEvidence 20261130050220_MakeCategoryAssistanceAttemptLifecycleExplicit \
     --project src/Infrastructure/Infrastructure.csproj -o down.sql
   docker exec -i receipts-db psql -U receipts -d receipts -v ON_ERROR_STOP=1 < down.sql
   ```

   The script runs in one transaction and also removes the migration's `__EFMigrationsHistory` row. (Generating it needs
   `POSTGRES_CONNECTION_STRING` set to any value; no connection is made.)
3. Start the older release: `dotnet run scripts/rollback.cs -- <tag>`.

Rolling back further than the previous release needs each newer migration's `Down` as well, newest first.

The local upgrade rehearsal ran these `Down` and `Up` scripts on a TEMPLATE copy of an upgraded production backup. Both
succeeded. After `Down`, the four trigger bodies were byte-identical to v0.19.0's, and the looser constraint was back.
