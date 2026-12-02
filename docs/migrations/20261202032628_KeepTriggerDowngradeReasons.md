# Migration: KeepTriggerDowngradeReasons

**Migration id:** `20261202032628_KeepTriggerDowngradeReasons`
**Date:** 2026-12-02

## What it does

When an approved mapping changes or a product leaves Active, the triggers `matching.invalidate_mapping_review_evidence`
and `matching.invalidate_target_review_evidence` move the affected purchases to NeedsReview with the reason
`mapping_changed` or `target_changed` ([normalization-review-state.md](../normalization-review-state.md)). Their update
passes through the BEFORE trigger `matching.guard_receipt_review_evidence`. The guard saw the reason change and rewrote
every such row to `source_changed`, and it also cleared the row's `NormalizationSourceHash`, which reset the age of its
review-work row. So the two documented reasons only appeared for items the save adapter had prepared.

This migration replaces only the guard function. The guard now lets a row through unchanged when its update is exactly
a trigger downgrade. That means all of these hold:

- the item is live before and after (not trashed);
- it ends NeedsReview with all seven evidence columns null;
- its reason is `mapping_changed` and it was `approved_mapping`, or its reason is `target_changed` and it was Verified;
- its description, item code, receipt, product link, assignment and mapping link did not change.

Every other unprepared write is handled as before. No data is rewritten. Rows that already carry `source_changed`
from an earlier mapping or product change keep it; the reason is informational and the item is in NeedsReview either way.

## Before deploying

Nothing to check. The migration only replaces a function body.

## Rolling back

`Down` restores the guard body from `20261201232526_ClearNeedsReviewEvidence`. Rows written under the new guard keep
their `mapping_changed`/`target_changed` reason, which the previous release already accepts (the reason check and
`CK_ReceiptItems_ReviewEvidence` allow both). The previous release's code runs safely on either guard body, so
`scripts/rollback.cs` alone is enough; to restore the old guard too, generate and apply the `Down` script:

```bash
dotnet ef migrations script 20261202032628_KeepTriggerDowngradeReasons 20261201232526_ClearNeedsReviewEvidence \
  --project src/Infrastructure/Infrastructure.csproj -o down.sql
docker exec -i receipts-db psql -U receipts -d receipts -v ON_ERROR_STOP=1 < down.sql
```
