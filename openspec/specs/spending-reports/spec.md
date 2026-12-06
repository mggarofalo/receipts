# spending-reports Specification

## Purpose

Defines the spending reports: the read-only `/api/reports/*` endpoints for spending by location, spending by normalized description, item descriptions, item cost over time, category trends, budget trends, uncategorized items and the health summary, and the Reports page at `/reports` that presents them. Category grouping, views and per-currency Top N are defined by `category-reporting`. Fixing rows in the uncategorized list is defined by `purchase-classification` and `category-assistance`. The duplicate and out-of-balance reports belong to `duplicate-detection` and `receipt-balance`, and item search belongs to `purchase-search`.

## Requirements

### Requirement: Report reads require sign-in and are shared
Every `/api/reports/*` endpoint in this spec SHALL require an authenticated caller, either a signed-in user of any role or an API key. An unauthenticated request SHALL receive 401. Reports SHALL cover all receipts in the system and SHALL NOT be scoped to the caller. Category reports follow the scope rules of `category-reporting`. The other reports here (location, normalized description, item descriptions, item cost, budget trends) SHALL also exclude items and receipts in the recycle bin.

#### Scenario: No credentials
- **WHEN** a client calls `GET /api/reports/spending-by-location` without a token or API key
- **THEN** the server returns 401

#### Scenario: Trashed receipt
- **WHEN** a receipt at "Costco" is in the recycle bin
- **THEN** its spending is missing from spending by location and budget trends

### Requirement: Paged report parameters
The spending-by-location, spending-by-normalized-description and uncategorized-items endpoints SHALL accept `page` (default 1, at least 1), `pageSize` (default 50, from 1 to 100), `sortDirection` (`asc` or `desc`) and a `sortBy` column from their own list, ignoring case. Any other value SHALL return 400 with a `detail` naming the allowed values or range. Each response SHALL carry `totalCount`, the number of rows on all pages.

#### Scenario: Page size too large
- **WHEN** a client requests `pageSize=101`
- **THEN** the server returns 400 with the `detail` "pageSize must be between 1 and 100"

#### Scenario: Unknown sort column
- **WHEN** a client requests spending by location with `sortBy=name`
- **THEN** the server returns 400 with a `detail` listing location, visits, total and averagePerVisit

### Requirement: Stable paging order
Paged reports SHALL break ties in the chosen sort with a fixed secondary order, so reading every page never skips or repeats a row.

#### Scenario: Ties across pages
- **WHEN** 60 locations share the same total and a client reads pages 1 and 2 with `pageSize=50`
- **THEN** the two pages together hold each of the 60 locations exactly once

### Requirement: Spending by location
`GET /api/reports/spending-by-location` SHALL group receipts by `location` within optional, inclusive `startDate` and `endDate`; a reversed range SHALL return 400 with a `detail`. Each row SHALL carry `location`, `visits` (receipts), `total` (their transaction amounts summed without regard to currency) and `averagePerVisit` (rounded to 2 places). A blank location SHALL appear as "(No Location)". `grandTotal` SHALL sum every row on every page.

#### Scenario: Two stores
- **WHEN** the range holds two receipts at "Costco" totalling $150 and one at "Target" totalling $40
- **THEN** the first row is "Costco" with visits 2, total 150 and averagePerVisit 75, `totalCount` is 2 and `grandTotal` is 190

#### Scenario: Open range
- **WHEN** a client omits both dates
- **THEN** every live receipt is counted

### Requirement: Spending by location sorting
Spending by location SHALL sort by `location`, `visits`, `total` or `averagePerVisit`, and SHALL default to `total` descending.

#### Scenario: Default sort
- **WHEN** a client sends no sort parameters
- **THEN** the location with the largest total comes first

### Requirement: Spending by normalized description grouping
`GET /api/reports/spending-by-normalized-description` SHALL group items by product identity. A verified item linked to an active identity SHALL count under that identity, named by its display label or else its canonical name. Excluded items SHALL form one "(Excluded)" row, and all other items one "(Needs review)" row. Rows SHALL be keyed by identity, so two identities with one label stay apart. Row totals and `grandTotal` (every row on every page) SHALL add amounts without regard to currency.

#### Scenario: Two identities share a label
- **WHEN** two different verified products both display "Milk"
- **THEN** the report shows two "Milk" rows with different `normalizedDescriptionId` values

#### Scenario: Unreviewed link
- **WHEN** an item is linked to a normalized description but not yet verified
- **THEN** its spending counts in the "(Needs review)" row, not under that identity

### Requirement: Spending by normalized description rows
Each row SHALL carry `canonicalName`, `normalizedDescriptionId` (null for the two synthetic rows), `normalizationReviewState` (`verified`, `excluded` or `needsReview`), `totalAmount`, `itemCount`, `firstSeen`, `lastSeen`, its most common `currency`, and `status` (`active` when verified, else null). `sortBy` SHALL be `canonicalName`, `totalAmount` or `itemCount`, defaulting to `totalAmount` descending.

#### Scenario: First and last seen
- **WHEN** an identity's items are on receipts dated 2025-01-04 and 2025-03-09
- **THEN** its row has `firstSeen` 2025-01-04 and `lastSeen` 2025-03-09

### Requirement: Spending by normalized description range
The report SHALL accept optional `from` and `to` date-times. Each SHALL be reduced to its UTC calendar day and compared with receipt dates, both inclusive. A `from` later than `to` SHALL return 400 with the `detail` "from must be before or equal to to".

#### Scenario: Reversed range
- **WHEN** a client sends `from=2025-03-01T00:00:00Z&to=2025-02-01T00:00:00Z`
- **THEN** the server returns 400 with the `detail` "from must be before or equal to to"

### Requirement: Item description lookup
`GET /api/reports/item-descriptions` SHALL return distinct item descriptions containing `search`, ignoring case, each with its `occurrences`. A missing or blank `search`, or one shorter than 2 characters counting any spaces, SHALL return 400 with the `detail` "search must be at least 2 characters". `limit` SHALL default to 20 and SHALL be from 1 to 50, else 400. Rows SHALL be ordered by occurrences, most first, then by description.

#### Scenario: Lookup
- **WHEN** "MILK 2%" appears 5 times and "Oat Milk" 2 times, and a client searches "milk"
- **THEN** the response lists "MILK 2%" (5) then "Oat Milk" (2)

#### Scenario: Too short
- **WHEN** a client searches "m"
- **THEN** the server returns 400 with a `detail`

#### Scenario: Leading space counts
- **WHEN** a client searches " m"
- **THEN** the server accepts it and looks for descriptions containing " m"

### Requirement: Item cost over time selection
`GET /api/reports/item-cost-over-time` SHALL require `description`, `normalizedDescription` or `categoryId`; with none, it SHALL return 400 with the `detail` "One of description, normalizedDescription, or categoryId is required". When several are sent, `description` SHALL win, then `normalizedDescription`, then `categoryId`. `description` SHALL match an item's description exactly, ignoring case.

#### Scenario: Missing selection
- **WHEN** a client calls item-cost-over-time with only dates
- **THEN** the server returns 400 with a `detail`

#### Scenario: Description wins
- **WHEN** a client sends both `description=MILK 2%` and `normalizedDescription=Milk`
- **THEN** only items described "milk 2%" (any case) are reported

### Requirement: Item cost by normalized description
With `normalizedDescription`, item cost over time SHALL include only verified items. It SHALL match items whose identity is displayed under that text, ignoring case. When no identity is displayed under that text, it SHALL match items whose identity's canonical name equals it.

#### Scenario: Several raw descriptions
- **WHEN** verified items "ORG MILK" and "MILK GAL" both belong to the identity displayed as "Milk"
- **THEN** `normalizedDescription=milk` reports both

### Requirement: Item cost by category
With `categoryId`, item cost over time SHALL include items typed as that category or a descendant, in the chosen `categoryView`, using `knowledgeCutoff` and `capturedCurrentRevisionId` as `category-reporting` defines. Unresolved items SHALL never match. Category inputs SHALL be validated as on the dashboard's spending-by-category endpoint, each failure returning 400 with a `detail`.

#### Scenario: Category includes children
- **WHEN** a client sends `categoryId` for "Grocery", and items are typed "Grocery > Dairy"
- **THEN** those items are included

### Requirement: Item cost over time series
`granularity` SHALL be `exact` (default), `monthly` or `yearly`, ignoring case; any other value SHALL return 400 with a `detail`. `exact` SHALL return one bucket per purchase, labelled `YYYY-MM-DD`, with its unit price. `monthly` and `yearly` SHALL return the plain average unit price per period, labelled `YYYY-MM` or `YYYY`. Each bucket SHALL carry its `currency`; currencies SHALL never share a bucket. Optional dates SHALL be inclusive; a reversed range SHALL return 400.

#### Scenario: Monthly average
- **WHEN** "MILK 2%" was bought in March 2025 at $3.00 and $4.00 a unit, both in USD
- **THEN** the monthly report holds one bucket "2025-03" with amount 3.50 and currency USD

#### Scenario: Two currencies
- **WHEN** the same item was bought in USD and in CAD in March 2025
- **THEN** the monthly report holds two "2025-03" buckets, one per currency

### Requirement: Category trends endpoint
`GET /api/reports/category-trends` SHALL return spending per category per period, as `category-reporting` defines, over a date range that defaults like the dashboard's. It SHALL accept `granularity`, `topN`, `categoryView`, `rollup`, `categoryId`, `knowledgeCutoff`, `capturedCurrentRevisionId`, `envelopeId` and `occasionId`. Envelope and occasion filters behave as `category-reporting` defines. Category inputs SHALL be validated as on the dashboard, each failure returning 400 with a `detail`.

#### Scenario: Envelope filter
- **WHEN** a client sends `envelopeId` for "Groceries"
- **THEN** only items recorded in that envelope are counted

### Requirement: Category trends series
For each currency, the `topN` largest categories SHALL each be a series, and the rest SHALL form one Other series. Each series SHALL carry its currency, state, path and purchase count. The response SHALL also carry the report metadata, `categories` labels, `currencyTotals` and `buckets`.

#### Scenario: Top N per currency
- **WHEN** USD spending covers 9 categories and a client requests `topN=7`
- **THEN** USD has 7 category series and one Other series holding the other 2

### Requirement: Trend granularity and Top N
Category trends and budget trends SHALL accept `granularity` of `daily`, `monthly` (default), `quarterly` or `yearly`, ignoring case, and `topN` from 1 to 50 (default 7). Any other value, or a `startDate` later than `endDate`, SHALL return 400 with a `detail`.

#### Scenario: topN out of range
- **WHEN** a client sends `topN=51`
- **THEN** the server returns 400 with the `detail` "topN must be between 1 and 50"

### Requirement: Budget trends grouping
`GET /api/reports/budget-trends` SHALL group spending by each item's recorded envelope (`groupBy=envelope`, the default) or occasion (`groupBy=occasion`); any other `groupBy` SHALL return 400 with a `detail`. Optional `envelopeId` and `occasionId` SHALL narrow the items, and with both an item SHALL match both. Items with none SHALL form a "No envelope" or "No occasion" group with a null `id`, named that way when it is shown as its own series.

#### Scenario: By occasion with an envelope filter
- **WHEN** a client requests `groupBy=occasion&envelopeId=<Groceries>`
- **THEN** only items recorded in Groceries are counted, grouped by their occasion

#### Scenario: Unassigned items
- **WHEN** some items in the range have no envelope
- **THEN** they appear as a "No envelope" series with a null `id`

### Requirement: Budget trends series
For each currency, the `topN` groups with the largest totals SHALL each be a series, and the rest SHALL form one Other series. The "No envelope" or "No occasion" group SHALL rank like any other: inside the top N it is its own series and Other excludes it; outside, it folds into Other. Each series SHALL carry `id`, `name`, `isActive`, `currency`, `isOther`, `total` and `purchaseCount`. An archived envelope or occasion SHALL keep its name, with `isActive` false.

#### Scenario: Archived envelope
- **WHEN** items were recorded in "Holiday 2024", which is now archived
- **THEN** the series is named "Holiday 2024" with `isActive` false

#### Scenario: Small unassigned group
- **WHEN** `topN=3` and the "No envelope" group is the fifth largest in USD
- **THEN** its spending is part of the USD Other series

### Requirement: Trend periods are dense and bounded
Both trend reports SHALL return one bucket per period from the start of the range to its end, with 0 where nothing was spent. Each bucket's `amounts` SHALL line up with the series, in order. With no `startDate`, buckets SHALL begin at the first period with spending. A range needing more than 5000 periods SHALL return 400 with a `detail` asking for a shorter range or coarser granularity. With no spending, series and buckets SHALL be empty.

#### Scenario: Zero-filled month
- **WHEN** there is spending in January and March 2025 and a client requests monthly trends for 2025-01-01 to 2025-03-31
- **THEN** the buckets are "2025-01", "2025-02" and "2025-03", and February's amounts are all 0

#### Scenario: Too many days
- **WHEN** a client requests daily trends from 2000-01-01 to 2025-12-31
- **THEN** the server returns 400 with a `detail`

### Requirement: Uncategorized items endpoint
`GET /api/reports/uncategorized-items` SHALL serve the Uncategorized items list defined by `purchase-classification`. `sortBy` SHALL be `description` (default), `total` or `itemCode`, with `sortDirection` defaulting to `asc`. Each row SHALL carry the item ID, receipt ID, item code, description, quantity, unit price, total with its currency, the receipt's location, and a `classificationState` of `missing_assignment`, `unclassified` or `unresolved_legacy`.

#### Scenario: Never classified
- **WHEN** an item has no assignment at all
- **THEN** its row has `classificationState` "missing_assignment"

### Requirement: Uncategorized items suggestion filter
The uncategorized-items endpoint SHALL accept `suggestion` of `any` (default), `with` or `without`; any other value SHALL return 400 with a `detail`. `with` and `without` SHALL keep only items Jev has or has not answered. The response SHALL carry `suggestionsAvailable`. When category assistance cannot suggest, the filter SHALL be ignored. Otherwise each row SHALL carry Jev's latest stored answer, as `category-assistance` defines.

#### Scenario: Filter without assistance
- **WHEN** category assistance is not available and a client requests `suggestion=with`
- **THEN** every untyped item is listed and `suggestionsAvailable` is false

#### Scenario: Bad filter value
- **WHEN** a client requests `suggestion=maybe`
- **THEN** the server returns 400 with a `detail` listing any, with and without

### Requirement: Health summary
`GET /api/reports/health-summary` SHALL return `outOfBalanceCount`, `duplicateGroupCount` and `uncategorizedItemCount`, without any report rows. `uncategorizedItemCount` SHALL count exactly the items the uncategorized-items report lists with `suggestion=any`. The other two counts SHALL follow `receipt-balance` and `duplicate-detection`. An empty system SHALL return 0 for all three.

#### Scenario: Counts agree with the list
- **WHEN** the uncategorized-items report has `totalCount` 12
- **THEN** the health summary's `uncategorizedItemCount` is 12

### Requirement: Reports hub
`/reports` with no `report` parameter SHALL show a Purchase history card linking to `/search`, and an Operational reports library. Its Spending group SHALL hold Spending by Location, Spending by Normalized Description, Category Trends, Spending by Envelope and Item Cost Over Time. Its Data Quality group SHALL hold Out of Balance, Duplicate Detection and Uncategorized Items. Each card SHALL open its report with the current `categoryView`, `startDate` and `endDate`.

#### Scenario: Open from the hub
- **WHEN** the hub URL holds `startDate=2026-01-01&endDate=2026-06-30` and a person opens Category Trends
- **THEN** Category Trends opens with the same dates

### Requirement: Health badges
Each data-quality card on the hub SHALL show a badge from the health summary: "All clear" for 0, or a sentence such as "3 uncategorized items". No badge SHALL show while the summary loads or after it fails. In the report picker, a data-quality report with a nonzero count SHALL show that count.

#### Scenario: Items need attention
- **WHEN** the health summary reports 3 uncategorized items and 0 out-of-balance receipts
- **THEN** the Uncategorized Items card shows "3 uncategorized items" and the Out of Balance card shows "All clear"

#### Scenario: Summary fails
- **WHEN** the health-summary request fails
- **THEN** the cards show no badges, and every card still opens its report

### Requirement: Choosing a report
The open report SHALL be named by the `report` URL parameter. An unknown slug SHALL show the hub, and `normalized-descriptions` SHALL redirect to `/admin/normalized-descriptions`. An open report SHALL offer All reports, Search purchase history, and a grouped picker. Switching reports SHALL keep `categoryView`, `startDate` and `endDate`, and SHALL drop the previous report's own parameters.

#### Scenario: Switch reports
- **WHEN** a person on Spending by Location sorted by visits picks Category Trends in the picker
- **THEN** Category Trends opens with the same dates and category view, and no `sortBy` parameter

#### Scenario: Old link
- **WHEN** a person opens `/reports?report=normalized-descriptions`
- **THEN** they are redirected to `/admin/normalized-descriptions`

### Requirement: Report state lives in the URL
Each report SHALL keep its date range, sort, page, page size and other choices in the URL, so a reload or shared link reopens the same view. A missing range SHALL default to the trailing 12 months ending today, and `startDate=all` SHALL mean no bounds. A malformed, reversed or one-sided range, or an unknown option, SHALL fall back to the default. Changing the range or the sort SHALL return to page 1.

#### Scenario: Default range
- **WHEN** a person opens Spending by Location on 2026-12-06 with no date parameters
- **THEN** the report covers 2025-12-06 through 2026-12-06

#### Scenario: Garbage date
- **WHEN** the URL holds `startDate=yesterday`
- **THEN** the report uses the trailing 12 months

### Requirement: Remembered page size
A page size of 10, 25, 50 or 100 chosen on a paged report SHALL be remembered in the browser for that report, and used when the URL names none. Without a remembered size, paged reports SHALL show 50 rows.

#### Scenario: Return visit
- **WHEN** a person chose 100 rows on Uncategorized Items and later opens it from the hub
- **THEN** the report shows 100 rows per page

### Requirement: CSV export
Spending by Location, Spending by Normalized Description, Uncategorized Items, Category Trends and Spending by Envelope SHALL offer Export CSV. A paged report's export SHALL contain every row of the report with the current sort and filters, not just the shown page, up to 10,000 rows. The file SHALL be named `<report>_<startDate>_<endDate>.csv` when both dates are set, else `<report>_<today>.csv`. The button SHALL read "Exporting..." and be disabled while it runs.

#### Scenario: Location export
- **WHEN** a person exports Spending by Location for 2026-01-01 to 2026-06-30
- **THEN** the browser saves `spending-by-location_2026-01-01_2026-06-30.csv` with the columns Location, Visits, Total and Average Per Visit

#### Scenario: Very long report
- **WHEN** the uncategorized-items report has 12,500 rows
- **THEN** the export holds the first 10,000 rows

### Requirement: Spending by location page
The Spending by Location report SHALL show the location count, the total spending, a bar chart of the first 10 rows on the page, and a sortable table of Location, Visits, Total and Avg/Visit. A newly sorted column SHALL start ascending for Location and descending otherwise; sorting it again SHALL flip it. Each location except "(No Location)" SHALL link to `/receipts?location=<location>`. With no rows, it SHALL show "No Data" and keep the date selector.

#### Scenario: Drill into a store
- **WHEN** a person clicks "Costco" in the table
- **THEN** the receipts list opens filtered to location "Costco"

### Requirement: Spending by normalized description page
The report SHALL show the row count, total spending, a bar chart of the first 10 rows on the page, and a table of Canonical Name, Items, Total and Share. Share SHALL be the row's total over `grandTotal`, to one decimal, or "—" when that is 0. Rows needing review SHALL carry an Unreviewed badge. A note SHALL warn that totals may combine currencies. A row with an identity SHALL link to `/search?normalizedDescriptionId=<id>` with the current dates.

#### Scenario: Drill into purchases
- **WHEN** a person clicks a verified "Milk" row while the report covers 2026
- **THEN** purchase search opens with that `normalizedDescriptionId`, `startDate=2026-01-01` and `endDate=2026-12-31`

### Requirement: Unreviewed note
When the current page of Spending by Normalized Description holds rows that need review, the report SHALL say how many and that their spend stays in the totals. Only for an Admin SHALL the note link to `/admin/normalized-descriptions`.

#### Scenario: Unreviewed note for a User
- **WHEN** a person with the User role sees 2 unreviewed rows on the page
- **THEN** the note says 2 buckets are awaiting review, and there is no Review them link

### Requirement: Trend report controls
Category Trends and Spending by Envelope SHALL pick granularity from the range like the dashboard (daily up to 93 days, monthly up to 730, else yearly) until the person presses Day, Month, Quarter or Year; a new range SHALL return to automatic. Both SHALL offer Top 3, 5, 7, 10 or 15, defaulting to 5 for Category Trends and 7 for Spending by Envelope. Both SHALL draw one stacked chart per currency, and SHALL show an error with Retry when loading fails.

#### Scenario: New range resets granularity
- **WHEN** a person pressed Year and then picks the 3M preset
- **THEN** the report switches back to daily buckets

### Requirement: Category trends page
Category Trends SHALL offer Category view, Rollup, Envelope and Occasion controls. It SHALL show a partial-history notice when unresolved amounts are included, the knowledge cutoff when one is set, and a Clear filter button when a category filter is set.

#### Scenario: Clear a category filter
- **WHEN** a person opens Category Trends from a link holding `categoryId` and presses Clear filter
- **THEN** the `categoryId` parameter is removed and every category is shown

### Requirement: Spending by envelope page
Spending by Envelope SHALL offer Group by Envelope or Occasion, and a filter on the other dimension only. Switching Group by SHALL drop a filter on the newly grouped dimension. Below each chart it SHALL list every series with its purchases and total, marking archived ones "(archived)".

#### Scenario: Group by occasion
- **WHEN** a person on Spending by Envelope filtered to occasion "Thanksgiving" switches Group by to Occasion
- **THEN** the occasion filter is dropped, and an Envelope filter is offered instead

#### Scenario: Archived envelope in the table
- **WHEN** a series is for archived envelope "Holiday 2024"
- **THEN** the table lists it as "Holiday 2024 (archived)"

### Requirement: Item cost over time page
The report SHALL let a person pick one item description or one category path; picking one SHALL clear the other and any normalized-description choice. The item picker SHALL search after 2 characters, 300 ms after typing stops, showing each match's count. The `normalized` URL parameter SHALL select a normalized description. With nothing chosen, the page SHALL ask the person to choose an item or category.

#### Scenario: Pick an item
- **WHEN** a person types "milk" and picks "MILK 2%"
- **THEN** the URL holds `item=MILK 2%` and the chart shows each purchase's unit price

#### Scenario: Nothing chosen
- **WHEN** a person opens the report with no item, category or normalized description
- **THEN** the page shows "Choose an item or category above to see its price history"

### Requirement: Item cost over time chart options
The Item Cost Over Time report SHALL offer Each purchase, Monthly and Yearly; a Trendline toggle, off by default, with a 3-, 6- or 12-period window; a Category view; and a "Known by" cutoff. It SHALL draw one chart per currency.

#### Scenario: Trendline
- **WHEN** a person turns on Trendline and picks the 6-period window
- **THEN** the URL holds `trendline=true&windowSize=6` and the chart adds a 6-period rolling average

### Requirement: Reports refresh after changes
Open reports and the health summary SHALL refetch when a receipt, item, transaction or adjustment changes, after a backup restore or Empty Trash purge, and when a normalized description is curated, whether the change came from this browser or in real time.

#### Scenario: Item fixed elsewhere
- **WHEN** another session gives a type to an untyped item while the hub is open
- **THEN** the hub refetches the health summary and the Uncategorized Items badge drops by one
