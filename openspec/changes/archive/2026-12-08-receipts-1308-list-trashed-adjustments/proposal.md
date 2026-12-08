## Why
The Recycle Bin never lists trashed adjustments, so a deleted adjustment can only be restored through the API, and Empty Trash (from the page or the command palette) destroys it without it ever being shown. Trashed envelopes and occasions are also purged unseen, and nothing tells the Admin.

## What Changes
- The Recycle Bin loads every trashed adjustment page by page and lists it in an "Adjustment" group with a Restore button, counted in the tabs and the Empty trash confirmation.
- Trashed envelopes and occasions stay unlisted (they have no restore route). Both Empty trash confirmations now say that trashed envelopes and occasions no longer in use are deleted too.

## Impact
- Affected specs: `trash`
- Affected code: `src/client/src/hooks/useAdjustments.ts`, `src/client/src/pages/RecycleBin.tsx`, `src/client/src/components/CommandPalette.tsx`, `src/client/src/lib/query-invalidation.ts`
