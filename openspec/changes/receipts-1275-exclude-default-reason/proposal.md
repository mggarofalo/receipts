## Why
The product chooser's "Exclude from product grouping" sends an `exclude` intent without a reason, but the server required a nonblank reason for `exclude`. Every receipt save carrying that choice failed with 400 `invalid_normalization_intent`, so a purchase could not be excluded from receipt entry.

## What Changes
- The server accepts `exclude` without a reason and records the default "Excluded from product grouping" on the purchase, and on a remembered mapping. A given reason is kept.
- The chooser keeps its one-click exclude.

## Impact
- Affected specs: `normalized-descriptions`
- Affected code: `ReceiptNormalizationPolicy`, `ApplicationDbContext.ReceiptNormalization`
