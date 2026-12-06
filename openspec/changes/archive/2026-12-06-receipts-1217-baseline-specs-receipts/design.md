# Design

## Context

See proposal.md (Why). This change writes specs only. The specs describe what the code does today. It changes no code, OpenAPI or schema, so there is no layer ownership to assign and no migration plan.

The specs were drafted from the code, its tests and `openapi/spec.yaml`. Each draft recorded file:line evidence for every requirement. A second reader then checked the most consequential claims: status codes, roles, limits, defaults and routes. Its corrections were applied. Examples: the 500 on a duplicate item template name, the 12-month fallback for a malformed dashboard range, the "No envelope" group ranking for Top N, and the case-sensitive sort parameters on purchase search. Where a claim described internals, such as locks, transactions or batch sizes, the requirement was cut back to the outcome a caller can observe.

`openspec validate --strict` warns when a requirement passes 500 characters. Several long requirements were split for that reason, so `accounts-and-cards` and `spending-reports` hold 37 requirements each.

## Goals / Non-Goals

**Goals:**
- One spec for each capability in the receipts, money records and reporting area, so an agent has an answer key.
- Each requirement states current behaviour, with evidence in the code or its tests.
- Each behaviour is specified once. Other specs reference the owner.
- Every place where the code looks wrong is listed below, not hidden in a spec.

**Non-Goals:**
- Fixing any suspected bug or drift. Each fix is a later spec change.
- Specifying implementation details, such as lock order, isolation levels, SQL, batch sizes and caching.
- Editing the nine existing specs or the capabilities in the two sibling changes.

## Decisions

### Capability boundaries
- **`receipt-records` owns the server behaviour of `GET /api/receipt-items/suggestions`.** The route is in its scope. `complete-receipt-entry` keeps only how the New Receipt page uses the suggestions, and references `receipt-records`.
- **`receipt-balance` owns the balance tolerances and the warning rules.** Its "Balance tolerances" requirement lists every live rule in one place. `complete-receipt-entry` references it for the balance bar and the submit check, and `occasions-and-trips` references it for which warnings exist.
- **`occasions-and-trips` owns the `GET /api/trips` response shape.** A trip is a read model with no entity, table or write route. It is too thin for its own spec, and no sibling covered it, so it sits with occasions. `receipt-records` references the shape for the Receipts list and the Receipt detail page.
- **Occasions have their own spec, apart from `envelope-attribution`.** Occasions live in the envelope code, but `envelope-attribution` does not mention them, and they have their own CRUD, uniqueness, archive and delete rules.
- **`trash` owns soft delete, cascade, the deleted lists, restore and Empty Trash.** The delete call on each entity stays in `receipt-records`.
- **`duplicate-detection` owns "acceptances are not audited"** and how an acceptance survives the trash. `trash` references both.
- **`item-templates` has no page any more.** The template management page was retired, and `/item-templates` redirects to `/receipts`. Templates appear only as rows in description suggestions, in the Add Item form's prefill and in the Recycle Bin. The Add Item form belongs to `receipt-records`. `item-templates` specifies only its template prefill and provenance.
- **`accounts-and-cards` owns the card picker** used in the transaction forms. `receipt-records` references it.
- **`FuzzySearchInput` and `SearchHighlight` are list filtering, not purchase search.** They filter and highlight the current page on the Receipts, Accounts and Cards pages. No spec in this change specifies them. A shared list-filtering spec could own them later.
- **`spending-reports` owns the health summary endpoint and the hub badges.** `receipt-balance` and `duplicate-detection` define what their counts mean. The duplicate and out-of-balance reports belong to those two specs, not to `spending-reports`.
- **Category semantics stay in `category-reporting`.** The dashboard, reports and purchase search specify only each endpoint's parameters and output shape. Fixing rows in the Uncategorized items list stays in `purchase-classification` and `category-assistance`.
- **`accounts-and-cards` and `spending-reports` stay whole despite 37 requirements.** The count comes from the length rule, not padding. Splitting each into an API spec and a page spec is possible later.

## Risks / Trade-offs

- **[A baseline of current behaviour can encode a bug as a requirement.]** → Every suspected bug is listed below. Fixing one is a normal spec change that modifies the requirement.
- **[A reader may treat a listed bug as intended.]** → The table says why each one looks wrong. Nothing in a spec should be read as a decision that the behaviour is right.
- **[Some claims rest on generated code that is not committed.]** → The 200-character limits on receipt location and occasion name come from generated DataAnnotations. An HTTP test proves the rule for receipt location. Occasions have no direct test.

### Suspected bugs
The first two rows can lose data. The rest are grouped by capability, most severe first.

| Capability | Behaviour the spec states | Why it looks wrong |
|---|---|---|
| trash | The Recycle Bin loads only the first 50 records of each type. Its tab counts and Empty Trash confirmation count come from those rows. | Empty Trash purges every trashed record, so it deletes records the page never showed under a count that understates them (`RecycleBin.tsx:189-194`). |
| trash | Adjustments, envelopes and occasions never appear in the Recycle Bin. Empty trash is disabled when only they are trashed. | The command palette can still empty the trash, so they are purged without ever being shown. A trashed adjustment can be restored only through the API or with its receipt. |
| trash | Empty Trash returns 204 when it keeps only envelopes, occasions or stranded trashed subcategories. | `retainedRecords` does not count them, so the client says "Trash emptied successfully" while records remain. |
| trash | `GET /api/receipts/deleted` returns `itemSubtotal` 0, `adjustmentTotal` 0 and `expectedTotal` equal to the tax. | These totals are wrong for any trashed receipt with items (`ReceiptsController.cs:150-160`). |
| trash | Empty Trash announces an `Account` change but no `Envelope` or `Occasion` change. | Accounts are never purged, and envelopes and occasions are (`TrashController.cs:30-39`). Other sessions can keep a stale list. |
| trash | Category and subcategory restore do not use the toast error policy. | A 409 there reaches the global error handler, unlike every other type. Not checked in a browser. |
| receipt-records | A batch update whose later id is missing returns 500. For transactions, a later id on another receipt also returns 500. | Only the first id is checked (`ReceiptItemRepository.cs:400`, `UpdateTransactionCommandHandler.cs:39`). It should be 400 or 404. |
| receipt-records | A transaction whose `cardId` names no card returns 500, on the transaction routes and on `/complete`. | The card is never checked, and the foreign-key failure is not mapped to a 4xx. |
| receipt-records, item-templates | `DELETE` on receipts, items, transactions, adjustments and item templates returns 204 for unknown ids. | Every delete handler returns true. OpenAPI promises 404, controller tests mock a false that cannot happen, and the template "deleted" notification lists ids that were not deleted. |
| receipt-records | The line total is computed from the unit price as sent, but the unit price is stored with 4 decimals. | A 5-decimal unit price gives a stored total that does not equal the stored price times quantity. |
| receipt-records | Item code suggestions take the "latest" item in a group as the one with the highest id. | Ids are random GUIDs, so the description, price and type shown come from an arbitrary purchase. |
| receipt-records | The Add Item form on the detail page requires an item code. | The server does not require one. |
| receipt-records | The Receipts list inline breakdown shows each item as quantity × unit price, unrounded (`Receipts.tsx:308`). | Everywhere else shows the rounded line total. |
| receipt-balance | Transaction writes accept a gap of up to 0.01. The list and client use 0.005. The report and health summary flag any non-zero gap. | A receipt the server accepts as balanced is then reported as out of balance. `docs/receipt-arithmetic.md` calls this intended. |
| receipt-balance | The out-of-balance report lists a receipt with items and no transactions. | The list calls the same receipt `noTransactions`, and the detail page shows no banner for it. |
| receipt-balance | A failed balance check is reported under the field key `Transactions`. | The detail page's transaction form cannot map that key, so the person sees only a toast. |
| receipt-balance | Warning messages format percentages with the server's culture. | The text ("30.0%" or "30.0 %") depends on the host locale. |
| complete-receipt-entry | The New Receipt and detail-page item forms accept unit price 0. The server refuses it, and the whole save fails with 400. | Client and server disagree. A free line passes the form and blocks the receipt. |
| complete-receipt-entry | Ctrl+Enter anywhere on the New Receipt page submits the payment draft. | The hotkey is registered globally, not scoped to the Transactions section (`useFormShortcuts.ts`). |
| complete-receipt-entry | `/complete` accepts negative tax. | The client requires tax of 0 or more, but the server has no tax rule on this route. |
| complete-receipt-entry | A replay returns the receipt as it is now and publishes another "created" notification. | A replay should return the original result, and nothing new was created (`CompleteReceiptWriter.cs:50-57`, `ReceiptsController.cs:213`). |
| complete-receipt-entry | The balance badge reads "Over by" when the receipt total exceeds the payments. | That is the case where payments fall short, so the wording reads backwards (`BalanceSidebar.tsx:41-46`). |
| item-templates | Creating or renaming a template to an existing live name returns 500. | The unique-index violation is not mapped. Restore answers the same case with 409. |
| item-templates | `GET /api/item-templates/similar` does not validate `limit` or `threshold`. | A negative `limit` reaches SQL and most likely returns 500. |
| item-templates | The Add Item form matches only the first 50 templates. | It reads one default page (`useItemTemplates()`), so later templates are never offered. |
| accounts-and-cards | The account delete confirmation says cards "will be unlinked". | The server refuses the delete with 409 whenever a card references the account. Nothing is unlinked (`AccountForm.tsx:124-126`). |
| accounts-and-cards | The merge 409 is plain JSON (`message`, `conflicts`) with no `detail`. | The error contract requires a problem document. The client depends on the current shape, so a fix is breaking. |
| accounts-and-cards | The merge and preview 404s have no body. | The service has a reason ("Target account not found."), which the contract says belongs in `detail`. |
| accounts-and-cards | When the preview reports conflicts, the merge dialog hides the impact alert but shows no conflict picker. | The picker appears only after a real merge returns 409, so the person must submit once blind. |
| accounts-and-cards | A merge announces only a bulk Card update. | No Account deletion is announced for the removed source accounts. The web client hides this, but other subscribers miss it. |
| accounts-and-cards | Editing a card whose account is inactive shows an empty Account field. | The form offers only active accounts, though the stored id is kept and saves. |
| accounts-and-cards | The Accounts and Cards pages search only the current page. | The server supports `q`, but the page filters on the client, so a row on page 2 cannot be found from page 1. |
| occasions-and-trips | The Receipt detail page shows each tax or adjustment warning twice. | The trip's `warnings` already include the receipt's warnings, and the page also adds `receipt.warnings` (`Trip.cs:27`, `ReceiptDetail.tsx:121-124`). |
| occasions-and-trips | Occasion writes publish no realtime change. | The client handles an `occasion` change kind, so other sessions keep a stale list. |
| occasions-and-trips | The occasion delete confirmation says it "is removed for good". | The server moves it to the trash, and only Empty Trash purges it. |
| duplicate-detection | A `totalTolerance` of `NaN`, `Infinity` or above about 7.9e28 returns 500. | The value is cast to decimal before validation (`ReportsController.cs:276`). It should be 400. |
| duplicate-detection | The report's receipt Delete dialog says "This action cannot be undone." | The delete is a soft delete, and the Recycle Bin can restore it. |
| spending-dashboard | Total spent, average trip, spending over time, by account and by store add amounts across currencies. | Category figures never mix currencies. These are wrong once a second currency appears. |
| spending-dashboard | The Recent strip shows each receipt's tax labelled "tax". | It looks like a placeholder for the receipt total (`Dashboard.tsx:192-194`). |
| spending-dashboard | With no range the page shows the last month. A malformed or one-sided range falls back to the last 12 months. | One page has two defaults. |
| spending-dashboard | `mostUsedAccount` groups by account name, and ties have no order. | Two accounts with the same name merge, unlike spending by account. The client does not show the field today. |
| spending-reports | Spending by location and by normalized description add amounts across currencies. | The trend and category reports keep currencies apart. The normalized page even warns about it. |
| spending-reports | Spending by normalized description reads `from` and `to` in the server's offset, then takes the UTC day. | On a server east of UTC, `from=2026-01-01` starts on 2025-12-31. |
| spending-reports | Item cost over time decides between label and name matching across all identities, inactive ones included. | An inactive identity's label can switch the match mode for everyone. |
| spending-reports | The "Top Locations by Spending" chart shows the top 10 rows of the current page and sort. | Sorting by name A–Z makes the chart show the first 10 names, not the top spenders. |
| spending-reports | A normalized-description row link titled "View cost over time" opens purchase search. | The title and the target disagree. |
| spending-reports | The item description lookup counts spaces in its 2-character minimum. | " a" passes and searches for " a". |
| purchase-search | Unit price bounds and the price and amount sorts compare numbers across currencies. | 3.00 CAD filters and sorts as if it were 3.00 USD. |
| purchase-search | The knowledge-cutoff field treats the typed time as UTC. | Item Cost Over Time treats the same parameter as local time. |
| purchase-search | The first click on Receipt date sorts oldest first. | The default order is newest first, so the first click flips it. Other report tables start measure columns descending. |
| purchase-search | A Reports link to `/search?categoryView=...` with no phrase shows the form and an empty result area. | The page gives no hint to type a phrase. |

### Left out on purpose
- Receipt photos and OCR. They were retired.
- The validation problem shape, paging errors, audit rows and realtime notifications. `api-conventions`, `change-audit-log` and `realtime-updates` own them.
- Budget choices and envelope fields on receipts and items: `envelope-attribution`.
- Item type and `classification` on item writes: `purchase-classification`.
- Normalization candidates, preview, intent and the product chooser: `normalized-descriptions`.
- YNAB chips, sync status, bulk push and YNAB account links: the YNAB specs in the sibling change.
- Category views, rollup, cutoffs and per-currency Top N: `category-reporting`.
- Occasions created by restructure plans: `category-restructure`.
- Backup export and import of every record here: `portable-backup`.
- The new taxonomy's archive and restore. It is a different mechanism from the trash.
- `Trip.Validate()`. No route calls it.
- Implementation details: lock order, isolation level, SQL, `ON CONFLICT`, the internal receipt fact lock, the similar-item reserve, export page size and health-count caching.
- Template embeddings and seed templates. Their only visible effect is in `/similar`, which is specified.
- Chart styling, screen-reader summaries, keyboard navigation, pagination widgets and saved filters.
- The command palette beyond its purchase preview.
- The duplicate CSV column layout. The spec names only the Export CSV button.
- The concurrent item, adjustment and tax edits that the balance check does not serialize. The docs accept this narrower scope.
- Clearing an occasion through an ordinary receipt or item edit. The code comments say only the budget-choice routes clear it.

### Open questions
- Is open access to every receipt write intended? No write here needs the Admin role.
- Should restoring through the API be Admin-only, given that the only restore UI is Admin-only?
- Should accepting a duplicate group be Admin-only and audited? Today any user accepts for everyone, with no audit trail.
- Should `DELETE` with unknown ids return 404 as documented, or is 204 the intended contract?
- Should the out-of-balance report skip receipts with no transactions, or use the list's 0.005 threshold?
- Should `/complete` reject an unbalanced receipt that has no transactions, given the client always requires one?
- Should the page de-duplicate warnings, or should the trip response stop repeating the receipt's warnings?
- Does an API-key caller have a write actor? If not, every API-key call with `clientRequestId` gets 403 `request_actor_required`.
- Should template create and rename answer a duplicate name with 409, as restore does?
- Should `/api/item-templates/similar` and `/history-candidates` stay public API? The client no longer calls `/history-candidates`.
- Should editing a card be allowed to leave an account with no cards, when the merge works to prevent exactly that?
- Should the merge 409 become a problem document with `conflicts` as an extension, given that this is a breaking change?
- Should account and card create return 201 with `Location`, as occasions do?
- Should trips fold into `receipt-records`, leaving an `occasions` capability?
- Should a trashed occasion be restorable from the Recycle Bin?
- Are occasion names meant to be unique only by exact case, so "Easter" and "easter" can both exist?
- Should dashboard totals, location and normalized-description totals, and purchase-search prices be split by currency?
- Should the dashboard default to 1 month, or to the 12 months every report uses?
- Should the server and the Category Trends page agree on one Top N default? The server uses 7 and the page uses 5.
- Should a first click on Receipt date sort newest first?
- Should a typed knowledge cutoff mean local time or UTC on every report page?

### Doc and OpenAPI drift
- OpenAPI promises 404 on the bulk deletes for receipts, items, transactions, adjustments and item templates. The code never returns it.
- OpenAPI describes adjustment types in camelCase. Responses return PascalCase, such as `LoyaltyRedemption`.
- The receipt date validators say the date "must be prior to the current date", but today passes.
- OpenAPI says item `classification` needs a `clientRequestId` query parameter. On `/complete` it is a body field.
- OpenAPI documents `itemTemplateId` as a provenance hint on item create. `/complete` drops it.
- `docs/receipt-use-case-boundary.md` says the complete-receipt writer persists confirmed identities and mappings. That belongs to `normalized-descriptions`.
- OpenAPI lists only 204 for `POST /api/item-templates/{id}/restore`. The code also returns 404 and 409.
- OpenAPI lists no 409 for template create or for `POST /api/categories/{id}/restore`, and no 403 for `/api/trash/purge`.
- `GET /api/item-templates/history-candidates` has no client caller. Only a mock handler remains.
- `AccountsController` says account delete is refused when a card or transaction references the account. The code checks cards only. The effect is the same today.
- A comment in `TrashService.cs:62-64` says un-accepting a duplicate shows up in the audit log. Acceptances are not audited, as `docs/duplicate-ownership.md` says.
- OpenAPI does not declare the 400 on `POST /api/reports/duplicates/accepted` and `/accepted/remove`.
- The duplicate endpoint descriptions say groups "share the same total". Total modes use a tolerance anchored on the lowest total.
- The spending-by-normalized-description description names a "(Not Normalized)" bucket. The code uses "(Needs review)" and "(Excluded)", and the constant is dead.
- The item description lookup still returns a `category` field that is always empty.
- The dashboard summary description says "most-used account/category". The category is the top-level item type by purchase count.
- A dashboard service test covers a `ytd` granularity that the controller rejects.
- `docs/purchase-search.md` says a phrase matches an active identity's name or label. The code also requires a verified, non-excluded link, and `includeUnreviewed` widens it.
- `docs/purchase-search.md` omits the blank-phrase exception for `normalizedDescriptionId` and `categoryId`.
