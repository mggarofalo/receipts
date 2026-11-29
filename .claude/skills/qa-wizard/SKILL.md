---
name: qa-wizard
description: >
  End-to-end test of the single-page New Receipt form (header, transactions,
  line items, balance, submit, discard), admin flows (audit log, recycle bin,
  user management), and error handling.
  Uses agent-browser + Aspire MCP. Produces a comprehensive pass/fail report.
allowed-tools: Bash, Read, Grep, Glob, mcp__aspire__list_resources, mcp__aspire__list_console_logs
user_invocable: true
argument: ""
---

# QA Wizard Testing

End-to-end test of the New Receipt form, admin-only features, and error handling flows.

The skill keeps its historical name `qa-wizard`; the receipt entry it tests used to be a
4-step wizard and is now one page at `/receipts/new`.

**Duration:** ~5 minutes

## Prerequisites

- Aspire must be running (F5 or `dotnet run --project src/Receipts.AppHost`)
- agent-browser must be installed globally
- At least one card must exist, because every transaction is paid by a card. Create one on `/cards` (under an account from `/accounts`) if none exists. A category path is optional for line items.

## References

Before starting, read the reference file:
- `references/qa-common.md` — Port discovery, login flow, form patterns

## Phase 1: Port Discovery + Auth

1. **Port Discovery:** Call `mcp__aspire__list_console_logs` for `frontend` resource, parse the base URL.
2. **Login:** Follow the login flow from `qa-common.md` (try `Admin123!@#` first, fall back to `QaTest2024!@#`, handle password change if needed).
3. **Verify:** Confirm dashboard loads.

## Phase 2: New Receipt Happy Path

`/receipts/new` is a **single-page form**, not a multi-step wizard: there is no stepper and
no Next button. The page shows, top to bottom, a receipt header (Location, Date, Tax Amount,
plus the optional Paid-from and Occasion chips), a **Transactions** card, a **Line Items**
card, an **Adjustments** card, and a sticky balance bar with **Cancel** and
**Submit Receipt**. Everything is saved in one request when you submit.

The values below are chosen so the receipt balances: one item at $10.00 + $1.50 tax =
$11.50 receipt total, paid by one $11.50 transaction. **Submit Receipt** stays disabled
until the receipt total and the transaction total agree to within $0.01.

### 2.1: Open the form

1. Navigate to the form:
   ```
   agent-browser open ${BASE_URL}/receipts/new
   ```
2. Wait and snapshot:
   ```
   agent-browser wait --load networkidle
   agent-browser snapshot -i
   ```
3. Verify:
   - H1 says "New Receipt"
   - The header fields Location, Date and Tax Amount are visible
   - Cards titled "Transactions", "Line Items" and "Adjustments" are visible
   - The balance bar shows "Receipt total" and a **Submit Receipt** button
   - There is no stepper and no **Next** button

4. Record: **Form loads — PASS/FAIL**

### 2.2: Receipt header

1. Fill **Location** (Combobox with `allowCustom`):
   - Click the Location combobox trigger button
   - Snapshot to see the popover
   - Type a custom value in the search input: `agent-browser fill @eN "QA Store"`
   - If there's a create/select option for "QA Store", click it; otherwise press Enter

2. Fill **Date** (DateInput; future dates are rejected):
   ```
   agent-browser fill @eN "2026-03-18"
   ```

3. Fill **Tax Amount** (CurrencyInput):
   - Try `agent-browser fill @eN "1.50"` first
   - If the value doesn't stick, use the nativeInputValueSetter pattern from `qa-common.md`

4. Leave **Paid from** and **Occasion** unset (both are optional).

5. Record: **Header — PASS/FAIL**

### 2.3: Transactions

1. Fill **Card** (Combobox, required):
   - Click the Card combobox trigger
   - Snapshot to see options
   - Click the first available card option. The **Account** combobox fills in from the card;
     it is a filter ("All accounts") and does not need to be set first.

2. Fill **Amount** (CurrencyInput, required): `11.50`

3. Check **Date** (DateInput, required). It defaults to the receipt date; if it is empty,
   fill `2026-03-18`.

4. Click the **Add** button in the Transactions card:
   ```
   agent-browser click @eN
   ```

5. Snapshot and verify the transaction appears in the table under the form (columns Card,
   Account, Amount, Date) with `$11.50`, and that the card header reads `Total: $11.50`.

6. Record: **Transactions — PASS/FAIL**

### 2.4: Line Items

1. Fill **Item Code** (optional, text input):
   ```
   agent-browser fill @eN "QA-1"
   ```

2. Fill **Description** (required, text input with a suggestions popover):
   ```
   agent-browser fill @eN "QA Test Item"
   ```
   - If a suggestions popover appears, dismiss it:
     ```
     agent-browser press Escape
     ```

3. Pick **Category** (optional category-path combobox):
   - Click the Category combobox and snapshot. The picker opens on a browse view:
     **Unclassified** first, then top-level categories. A category with children reads
     "<name>, N subcategories", and clicking it opens that level instead of selecting it.
   - Do not pick **Unclassified**; it skips path selection. Type a few letters into the
     "Search category paths" box and click a full path result (paths read like
     "Food / Dairy"), or open a top-level category and pick a child.
   - Snapshot and check that the picker now shows the chosen path
   - If no categories exist beyond Unclassified, leave it empty; the item still saves

4. Check **Qty** (required). It defaults to `1`; if not, fill `1`.

5. Fill **Unit Price** (CurrencyInput, required): `10.00`

6. Click **Add Item**:
   ```
   agent-browser click @eN
   ```

7. Snapshot and verify the item appears in the table (columns Description, Qty, Unit Price,
   Line Total, Category) with "QA Test Item" and `$10.00`.

8. Record: **Line Items — PASS/FAIL**

### 2.5: Balance and Submit

1. Snapshot the balance bar:
   ```
   agent-browser snapshot -i
   ```
   Verify "Receipt total" shows `$11.50` and the badge reads **Balanced**. (Unbalanced, it
   reads "Remaining: $X" or "Over by $X" and **Submit Receipt** is disabled.)

2. Optionally expand **Balance details** and check Subtotal `$10.00`, Tax `$1.50`,
   Adjustments `$0.00`, Expected Total `$11.50`, Transaction Total `$11.50`.

3. Click **Submit Receipt**:
   ```
   agent-browser click @eN
   ```

4. Wait for redirect:
   ```
   agent-browser wait --load networkidle
   ```

5. Check URL:
   ```
   agent-browser get url
   ```
   Expected: URL matches `/receipts/{id}` (a GUID, not `/receipts/new`). A "Receipt saved"
   toast appears.

6. Verify the receipt detail page loads:
   ```
   agent-browser get title
   agent-browser snapshot
   ```
   The title contains "Receipt Detail", and the page shows "QA Store", the $11.50
   transaction and "QA Test Item".

7. Screenshot:
   ```
   agent-browser screenshot "$TEMP/qa-wizard-receipt-created.png"
   ```

8. Record: **Submit — PASS/FAIL**

## Phase 3: Cancel/Discard

1. Navigate to the form again:
   ```
   agent-browser open ${BASE_URL}/receipts/new
   ```

2. Wait and snapshot:
   ```
   agent-browser wait --load networkidle
   agent-browser snapshot -i
   ```

3. Enter some data so the form counts as unsaved:
   - Click the Location combobox and enter "Discard Test"

4. Click **Cancel** in the balance bar:
   ```
   agent-browser snapshot -i
   agent-browser click @eN  (the "Cancel" button next to "Submit Receipt")
   ```

5. Verify the discard confirmation dialog appears:
   ```
   agent-browser snapshot -i
   ```
   Look for the "Discard receipt?" title and the "Continue editing" / "Discard" buttons.

6. Click **Discard**:
   ```
   agent-browser click @eN
   ```

7. Wait and verify redirect to `/receipts`:
   ```
   agent-browser wait --load networkidle
   agent-browser get url
   ```
   Expected: URL ends with `/receipts`

8. Record: **Cancel/Discard — PASS/FAIL**

The same dialog guards in-app navigation (sidebar links, Back) while the form holds unsaved
data. With an empty form, **Cancel** goes straight to `/receipts` without a dialog.

## Phase 4: Admin Flows

Test admin-only features.

### 4.1: Audit Log

1. Navigate to audit log:
   ```
   agent-browser open ${BASE_URL}/audit
   ```

2. Wait and snapshot:
   ```
   agent-browser wait --load networkidle
   agent-browser snapshot
   ```

3. Verify:
   - H1 says "Audit Log"
   - Table with audit entries renders
   - Look for entries related to the receipt created in Phase 2

4. Record: **Audit Log — PASS/FAIL**

### 4.2: Recycle Bin

1. First, soft-delete a receipt to test with. Navigate to the receipts list and find one with a delete option. If no delete option is available on the list page, navigate to a receipt detail and look for a delete button there.

   Alternative approach if direct delete isn't available:
   - Soft-delete a receipt item via `/receipt-items` (check a checkbox, click Delete, confirm)
   - Then verify it appears in the recycle bin

2. Navigate to recycle bin:
   ```
   agent-browser open ${BASE_URL}/trash
   ```

3. Wait and snapshot:
   ```
   agent-browser wait --load networkidle
   agent-browser snapshot
   ```

4. Verify:
   - H1 says "Recycle Bin"
   - Page renders with tabs for different entity types
   - Look for the soft-deleted item

5. If a deleted item is found, test restore:
   - Find the restore button for the item
   - Click it
   - Verify the item is removed from the trash list

6. Record: **Recycle Bin — PASS/FAIL**

### 4.3: User Management

1. Navigate to user management:
   ```
   agent-browser open ${BASE_URL}/admin/users
   ```

2. Wait and snapshot:
   ```
   agent-browser wait --load networkidle
   agent-browser snapshot
   ```

3. Verify:
   - H1 says "User Management"
   - Table of users renders
   - Admin user (`admin@receipts.local`) appears in the list

4. Record: **User Management — PASS/FAIL**

## Phase 5: Error Handling

### 5.1: 404 Page

1. Navigate to a non-existent route:
   ```
   agent-browser open ${BASE_URL}/this-does-not-exist
   ```

2. Wait and snapshot:
   ```
   agent-browser wait --load networkidle
   agent-browser snapshot
   ```

3. Verify:
   - "Page Not Found" heading appears
   - Page renders without JS errors

4. Record: **404 Page — PASS/FAIL**

### 5.2: Unauthorized Redirect

1. Clear auth:
   ```
   agent-browser eval "localStorage.clear(); sessionStorage.clear();"
   ```

2. Navigate to protected route:
   ```
   agent-browser open ${BASE_URL}/receipts
   ```

3. Wait and check:
   ```
   agent-browser wait --load networkidle
   agent-browser get url
   ```

4. Verify redirect to `/login`.

5. Record: **Unauth Redirect — PASS/FAIL**

### 5.3: Form Validation

1. Log back in (follow login flow from `qa-common.md` using `QaTest2024!@#` or `Admin123!@#`).

2. Navigate to the form:
   ```
   agent-browser open ${BASE_URL}/receipts/new
   ```

3. Wait and snapshot:
   ```
   agent-browser wait --load networkidle
   agent-browser snapshot -i
   ```

4. Without filling any fields, click **Submit Receipt**. On an empty form the totals are
   both $0.00, so the badge reads "Balanced" and the button is enabled:
   ```
   agent-browser click @eN  (the "Submit Receipt" button)
   ```

5. Snapshot and verify validation errors appear and nothing is saved:
   ```
   agent-browser snapshot -i
   agent-browser get url
   ```
   Look for "Location is required" and "Date is required". The URL is still `/receipts/new`.

6. Optional: fill a valid header (Location, a past Date, Tax Amount `0`) and submit again
   with no transactions. Everything is $0.00, so the form is balanced, and you should see
   the toast "Add at least one transaction." Then set Tax Amount to `1.50` and add a $1.50
   transaction but no item. Tax alone now matches the transaction, so **Submit Receipt**
   is enabled; submit and expect "Add at least one line item." (A transaction that tax or
   items don't cover leaves the button disabled, and the toast can't appear.)

7. Record: **Form Validation — PASS/FAIL**

## Phase 6: Report

Generate and display a comprehensive markdown report:

```markdown
# QA Wizard Report

**Date:** YYYY-MM-DD  |  **Base URL:** {BASE_URL}  |  **Result:** {PASS/FAIL}

## New Receipt Happy Path

| Phase | Status | Details | Screenshot |
|-------|--------|---------|------------|
| Form loads | PASS | Header, Transactions, Line Items, Adjustments, balance bar; no stepper | — |
| Header | PASS | Location, date, tax filled | — |
| Transactions | PASS | Transaction added ($11.50) | — |
| Line Items | PASS | Item added (QA Test Item, $10.00) | — |
| Submit | PASS | Balanced, receipt saved, redirected to /receipts/{id} | $TEMP/qa-wizard-receipt-created.png |

## Cancel/Discard

| Test | Status | Details |
|------|--------|---------|
| Cancel with data | PASS | Discard dialog shown, redirected to /receipts |

## Admin Flows

| Feature | Status | Details |
|---------|--------|---------|
| Audit Log | PASS | Entries rendered, new receipt's entries found |
| Recycle Bin | PASS | Deleted items shown, restore works |
| User Management | PASS | User list rendered, admin visible |

## Error Handling

| Test | Status | Details |
|------|--------|---------|
| 404 Page | PASS | "Page Not Found" rendered |
| Unauth Redirect | PASS | Redirected to /login |
| Form Validation | PASS | Required field errors shown |

## Summary

- New receipt: {N}/{N} checks passed
- Admin: {N}/{N} flows passed
- Error handling: {N}/{N} tests passed

**Overall: {PASS/FAIL}**
```

## Phase 7: Cleanup

```
agent-browser close
```

Print summary:
```
QA wizard: {receipt_passed} new-receipt checks, {admin_passed} admin flows, {error_passed} error tests. Overall: {PASS/FAIL}
```

## Important Rules

- Every `agent-browser` command is a **separate Bash tool call** (no `&&` chaining).
- Screenshots go to **`$TEMP`** only.
- Ports are **never hardcoded** — discover via Aspire MCP.
- After any navigation or form interaction, take a fresh snapshot.
- The New Receipt form creates real data (receipts, transactions, items). This is expected for QA testing.
- If no card exists, the Card combobox is empty and no transaction can be added. Note it in the report and create a card on `/cards` first.
