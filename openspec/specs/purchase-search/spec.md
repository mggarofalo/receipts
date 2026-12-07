# purchase-search Specification

## Purpose

Defines purchase search: finding individual receipt items by words, store, date, unit price, product identity or category through `GET /api/search/purchases`, the Purchase history page at `/search`, and the purchase preview in the command palette. It returns recorded line facts one purchase per row and never groups or averages them. Category views and cutoffs follow `category-reporting`; aggregated spending lives in `spending-reports` and `spending-dashboard`.

## Requirements

### Requirement: Search requires sign-in and is shared
`GET /api/search/purchases` SHALL require an authenticated caller, either a signed-in user of any role or an API key. An unauthenticated request SHALL receive 401. Results SHALL cover all receipts in the system and SHALL NOT be scoped to the caller. The Purchase history page SHALL be shown only to a signed-in person.

#### Scenario: No credentials
- **WHEN** a client calls `GET /api/search/purchases?q=milk` without a token or API key
- **THEN** the server returns 401

### Requirement: Query and paging validation
The search phrase `q` SHALL be trimmed. It SHALL hold 2 to 200 characters, or SHALL be absent or blank when `normalizedDescriptionId` or `categoryId` is given. `offset` SHALL default to 0 and SHALL be 0 or more. `limit` SHALL default to 25 and SHALL be from 1 to 100. A request that breaks any of these rules SHALL return 400 with a problem document whose `detail` states the rule, and SHALL NOT run the search.

#### Scenario: Phrase too short
- **WHEN** a client searches `q=%20m%20`
- **THEN** the server returns 400 with a `detail` saying q must contain between 2 and 200 characters after trimming

#### Scenario: Blank phrase with an identity
- **WHEN** a client sends no `q` and `normalizedDescriptionId=<Milk>`
- **THEN** the server returns 200 with every visible purchase of that identity

#### Scenario: Limit too large
- **WHEN** a client sends `limit=101`
- **THEN** the server returns 400 with a `detail`

### Requirement: What a phrase matches
A phrase SHALL match a purchase when it appears, ignoring case, inside the item's description, item code or store, or its linked identity's canonical name or display label. The characters `%`, `_` and `\` SHALL match only themselves. An identity SHALL count only when it is active, the link is verified and the item is not excluded; `includeUnreviewed=true` SHALL also admit pending identities and unverified links. Description, code and store SHALL always be searchable.

#### Scenario: Match by store
- **WHEN** a client searches "costco"
- **THEN** every purchase on a receipt at "Costco Wholesale" is returned

#### Scenario: Wildcard is literal
- **WHEN** a client searches "50%" and items are described "50% OFF" and "500 G"
- **THEN** only "50% OFF" is returned

#### Scenario: Unreviewed identity
- **WHEN** an item described "ORG WHL MLK" has an unverified link to the identity "Whole Milk", and a client searches "whole milk"
- **THEN** the item is not returned unless `includeUnreviewed=true` is sent

### Requirement: Scope of the search
Search SHALL cover receipts of every date unless a date filter is given. Items in the recycle bin, and items whose receipt is in the recycle bin, SHALL be excluded. Every filter SHALL be applied before counting and paging, so `total` counts all matches.

#### Scenario: Old purchase
- **WHEN** the only "eggnog" purchase is on a receipt from 2019 and 300 newer purchases match other searches
- **THEN** searching "eggnog" returns it, with `total` 1

#### Scenario: Trashed receipt
- **WHEN** a matching item's receipt is in the recycle bin
- **THEN** the item is not returned and not counted

### Requirement: Store, date and price filters
The search SHALL accept `location`, `startDate`, `endDate`, `minUnitPrice` and `maxUnitPrice`. `location` SHALL be trimmed and SHALL match stores containing it, ignoring case and taking wildcards literally; blank means no store filter. Dates SHALL bound the receipt date and prices the unit price, inclusively. A `location` over 200 characters, an `endDate` before `startDate`, a negative price, or a `maxUnitPrice` below `minUnitPrice` SHALL each return 400 with a `detail`.

#### Scenario: Inclusive price bounds
- **WHEN** a client sends `minUnitPrice=2.50&maxUnitPrice=3.00` and items cost 2.50, 2.75 and 3.01
- **THEN** the items at 2.50 and 2.75 are returned

#### Scenario: Reversed dates
- **WHEN** a client sends `startDate=2025-03-01&endDate=2025-02-01`
- **THEN** the server returns 400 with the `detail` "endDate must not be earlier than startDate."

### Requirement: Prices compare without currency
Unit price bounds, and sorts by `unitPrice` or `totalAmount`, SHALL compare the recorded numbers without regard to currency.

#### Scenario: Mixed currencies
- **WHEN** items cost 3.00 USD and 2.80 CAD a unit and a client sends `maxUnitPrice=2.90`
- **THEN** only the 2.80 CAD item is returned

### Requirement: Product identity filter
With `normalizedDescriptionId`, the search SHALL return only items linked to that identity whose link is verified and who are not excluded. With `includeUnreviewed=true`, unverified links and a pending identity SHALL also count. A rejected or otherwise inactive identity SHALL return no rows.

#### Scenario: Identity history
- **WHEN** "Whole Milk" has 3 verified items and 1 unverified item, and a client filters by its ID
- **THEN** the 3 verified items are returned

#### Scenario: Include unreviewed
- **WHEN** the same client adds `includeUnreviewed=true`
- **THEN** all 4 items are returned

### Requirement: Category filter
With `categoryId`, the search SHALL return only items typed as that category or a descendant, in the `categoryView` chosen (`asClassified` by default, or `currentHierarchy`). It SHALL honour `knowledgeCutoff` and `capturedCurrentRevisionId` as `category-reporting` defines. Unclassified, missing and unresolved items SHALL never match a category filter.

#### Scenario: Subcategories included
- **WHEN** a client filters by "Grocery" and items are typed "Grocery > Dairy" and "Grocery"
- **THEN** both items are returned

#### Scenario: Recorded path after a move
- **WHEN** "Snacks" moved from "Grocery" to the root, and a client filters by "Grocery" in `asClassified`
- **THEN** items classified under "Grocery > Snacks" before the move are still returned

### Requirement: Category input validation
The search SHALL return 400 with a `detail` for each of these inputs: an unknown `categoryView`; a `knowledgeCutoff` that is not an ISO UTC timestamp ending in `Z`; an all-zero `categoryId` or `capturedCurrentRevisionId`; a `capturedCurrentRevisionId` sent without `currentHierarchy`; and a `capturedCurrentRevisionId` that names no taxonomy revision.

#### Scenario: Unknown pinned revision
- **WHEN** a client sends `categoryView=currentHierarchy` with a `capturedCurrentRevisionId` that names no revision
- **THEN** the server returns 400 with a `detail`

### Requirement: Sorting
`sortBy` SHALL be `date` (the default), `description`, `location`, `unitPrice`, `quantity` or `totalAmount`. `sortDirection` SHALL be `asc` or `desc` (the default). Both SHALL match exactly, with case; any other value, such as `Date`, SHALL return 400 with a `detail`. The whole result SHALL be sorted before paging, with ties ordered by receipt ID and then item ID.

#### Scenario: Default order
- **WHEN** a client searches without sort parameters
- **THEN** results come newest receipt date first

#### Scenario: Wrong case
- **WHEN** a client sends `sortDirection=DESC`
- **THEN** the server returns 400 with the `detail` "sortDirection must be asc or desc."

#### Scenario: Unknown column
- **WHEN** a client sends `sortBy=store`
- **THEN** the server returns 400 with a `detail` listing the allowed columns

### Requirement: Result rows
Each row SHALL carry, as recorded, the item `id`, `receiptId`, receipt `date`, `location`, `description`, `receiptItemCode`, `quantity`, `unitPrice` with `unitPriceCurrency`, and `totalAmount` with `totalAmountCurrency`. It SHALL carry `normalizationReviewState` (`verified`, `excluded` or `needsReview`), and `categoryState`, `categoryPath`, `categoryId` and `pathRevisionId` in the selected view.

#### Scenario: Historical price
- **WHEN** an item was recorded at 3.4999 USD a unit
- **THEN** its row carries `unitPrice` 3.4999 and `unitPriceCurrency` "USD"

### Requirement: Visible product identity on a row
A row SHALL carry `normalizedDescriptionId` and `normalizedDescription` (the display label, or else the canonical name) only when its identity would count for matching under the same `includeUnreviewed` rule. Otherwise both SHALL be null.

#### Scenario: Unverified link hidden
- **WHEN** an item has an unverified link to "Whole Milk" and the search omits `includeUnreviewed`
- **THEN** its row has null `normalizedDescriptionId` and `normalizedDescription`

### Requirement: Response metadata
The response SHALL carry `total`, `offset`, `limit`, `categoryView`, `knowledgeCutoff` and `assignmentSelection`. It SHALL carry `currentRevisionId` only in `currentHierarchy`, naming the revision it used.

#### Scenario: Pinned revision returned
- **WHEN** a client searches in `currentHierarchy` without `capturedCurrentRevisionId`
- **THEN** the response's `currentRevisionId` names the current taxonomy revision it used

### Requirement: Search never writes
Search SHALL NOT change any data. `total` and the page of rows SHALL NOT be guaranteed to come from one snapshot.

#### Scenario: Repeat search
- **WHEN** a client runs the same search twice with no writes in between
- **THEN** both responses are identical and nothing in the system has changed

### Requirement: Purchase history page URL state
The Purchase history page at `/search` SHALL keep its phrase (`q`), `offset`, `limit`, sort, filters, category choices, `includeUnreviewed` and `normalizedDescriptionId` in the URL. An invalid `offset` SHALL be read as 0, and a valid one rounded down to the start of its page. A page size of 10, 25, 50 or 100 SHALL be remembered in the browser. Changing the phrase, a filter, the category or the sort SHALL return to the first page.

#### Scenario: Shared link
- **WHEN** a person opens `/search?q=hot+dogs&offset=50&limit=25`
- **THEN** the page searches "hot dogs" and shows page 3

#### Scenario: Ragged offset
- **WHEN** the URL holds `offset=37&limit=25`
- **THEN** the page shows rows from offset 25

### Requirement: Search form
The page SHALL offer a search box labelled "Search purchases" and a Search button. Submitting fewer than 2 characters SHALL show "Enter at least 2 characters." unless a category or product identity filter is set. More than 200 characters SHALL show "Use at most 200 characters." Submitting a phrase SHALL clear the product identity filter. The page SHALL send no request while the phrase is invalid.

#### Scenario: One letter
- **WHEN** a person submits "m" with no category chosen
- **THEN** the form shows "Enter at least 2 characters." and no request is sent

#### Scenario: Category without a phrase
- **WHEN** a person has chosen the category "Grocery" and submits an empty phrase
- **THEN** the page searches all Grocery purchases

### Requirement: Filter form
The page SHALL offer Store contains, From date, To date, Minimum unit price and Maximum unit price. They SHALL apply together when the person presses Apply filters, never while typing; Clear filters SHALL empty and apply them all. An invalid field SHALL show its message beside it, such as "Maximum price must not be less than minimum price.". Invalid filters in the URL SHALL show "Some filters are invalid. Adjust them and apply again." and send no request.

#### Scenario: Reversed prices
- **WHEN** a person enters a minimum of 5 and a maximum of 2 and presses Apply filters
- **THEN** the form shows "Maximum price must not be less than minimum price." and the URL is unchanged

### Requirement: Category controls
The page SHALL offer a category picker, noted "Includes subcategories.", and a Category view choice of "As classified at the time" or "Current hierarchy". An optional "Assignments known by (UTC)" field SHALL set `knowledgeCutoff`. Clear category and Clear cutoff SHALL remove those choices. A category missing from the current taxonomy SHALL show "Selected category is no longer in the current taxonomy. Results still use its saved ID."

#### Scenario: Retired category
- **WHEN** a shared link names a category that the current taxonomy no longer holds
- **THEN** the page shows the retired-category notice and still searches by that ID

### Requirement: Current hierarchy is pinned
When a `currentHierarchy` search loads, the page SHALL write the revision it used into `capturedCurrentRevisionId`, so later pages and reloads keep the same hierarchy. Changing the category or the view SHALL drop that pin. If categories fail to load, the page SHALL say so and keep the other filters working.

#### Scenario: Hierarchy pinned across pages
- **WHEN** a person searches in Current hierarchy and another session then moves a category before they open page 2
- **THEN** page 2 uses the same revision as page 1

### Requirement: Results table
The page SHALL show "N matching purchases", then `for “q”`, " in this category" or " for this product identity". Its table SHALL have sortable Receipt date, Item, Store, Unit price, Quantity and Line total columns, and a View receipt link; a newly sorted column SHALL start ascending. Each Item cell SHALL show the description, code, review state, any visible identity, and the category path or a state label. Prices SHALL show their currency code, with up to 4 decimals for unit prices.

#### Scenario: Row content
- **WHEN** a verified "Whole Milk" item typed "Grocery / Dairy" at 3.4999 USD is shown
- **THEN** its row shows "Verified product: Whole Milk", "Grocery / Dairy", and a unit price of "USD 3.4999"

### Requirement: Recorded prices notice
The page SHALL note that prices are recorded per item and that package sizes and measurement units are not standardized. Line totals SHALL show 2 decimals.

#### Scenario: Notice shown
- **WHEN** a person opens `/search`
- **THEN** the page states that prices are recorded per item and that package sizes and units are not standardized

### Requirement: Empty, loading and error states
While a search runs, the page SHALL show "Searching purchases…". With no matches, it SHALL show "No purchases match these filters. Try another category, item name, code, or store." A later page that comes back empty SHALL show "No purchases on this page. Return to the first page to see current results." and a First page button. A failed request SHALL show the problem's `detail`, or "Purchase history could not be loaded.", with a Retry button.

#### Scenario: Page emptied by deletions
- **WHEN** a person is on page 3 and the results shrink to one page
- **THEN** the page shows the empty-page message and a First page button that returns to offset 0

#### Scenario: Server refuses
- **WHEN** a shared link pins a deleted revision and the server returns 400 with `detail` "capturedCurrentRevisionId does not identify a taxonomy revision"
- **THEN** the page shows that text and a Retry button

### Requirement: Command palette preview
The command palette SHALL preview purchases once its text holds 2 to 200 characters after trimming. It SHALL wait 200 ms after typing stops, hiding earlier results meanwhile, and then show up to 5 matches under "Purchase history" with description, unit price, date and store. Choosing one SHALL open its receipt. A last entry, "See all N matching purchases" (or "Search all purchase history" before results arrive), SHALL open `/search?q=<phrase>`.

#### Scenario: Preview and open
- **WHEN** a person types "hot dogs" in the palette and waits
- **THEN** up to 5 matching purchases appear, and choosing one opens its receipt

#### Scenario: See all
- **WHEN** the preview found 37 matches and the person chooses "See all 37 matching purchases"
- **THEN** the palette closes and `/search?q=hot+dogs` opens

### Requirement: Command palette preview failure
If the palette's purchase preview fails, the palette SHALL show "Purchase search unavailable." with a Retry button, and SHALL keep its other results and commands.

#### Scenario: Preview fails
- **WHEN** the purchase search request from the palette returns 500
- **THEN** the "Purchase history" group shows "Purchase search unavailable." and a Retry button

### Requirement: Results refresh after changes
Search results on the page and in the palette SHALL refetch when a receipt, receipt item, transaction or adjustment changes, after a backup restore or Empty Trash purge, and when a normalized description is curated, whether the change was made in this browser or reported in real time.

#### Scenario: Identity verified elsewhere
- **WHEN** an Admin verifies an item's link to "Whole Milk" in another session while the page shows a "whole milk" search
- **THEN** the page refetches and includes that item
