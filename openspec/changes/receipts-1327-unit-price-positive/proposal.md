## Why
The item forms accepted a unit price of 0, but the server requires a unit price above 0. A free line passed the form, and the whole complete-receipt save then failed with 400 "Unit price must be positive." and nothing was saved.

## What Changes
- Zero-priced lines are not valid. The shared item draft schema, used by the New Receipt line items (add and edit) and the receipt detail Add Item form, rejects a unit price of 0 with the server's message "Unit price must be positive."

## Impact
- Affected specs: `complete-receipt-entry`
- Affected code: `src/client/src/lib/receipt-item-draft.ts` and its tests
