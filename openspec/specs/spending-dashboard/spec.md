# spending-dashboard Specification

## Purpose

Defines the spending dashboard: the read-only `/api/dashboard/*` endpoints and the Dashboard page at `/` that every signed-in person sees first. It covers the date range, the summary figures, spending over time, and spending by category, account and store. How category figures are grouped, viewed and split by currency is defined by `category-reporting`, which this spec references rather than repeats. Detailed reports live in `spending-reports`, and item-level search lives in `purchase-search`.

## Requirements

### Requirement: Dashboard reads require sign-in and are shared
Every `/api/dashboard/*` endpoint SHALL require an authenticated caller, either a signed-in user of any role or an API key. An unauthenticated request SHALL receive 401. The figures SHALL cover all receipts in the system and SHALL NOT be scoped to the caller. The Dashboard page SHALL be shown only to a signed-in person.

#### Scenario: No credentials
- **WHEN** a client calls `GET /api/dashboard/summary` without a token or API key
- **THEN** the server returns 401

#### Scenario: Ordinary user
- **WHEN** a person with the User role calls `GET /api/dashboard/spending-by-store`
- **THEN** the server returns 200 with spending for every store in the range

### Requirement: Date range defaults and validation
Every dashboard endpoint except earliest-receipt-year SHALL accept optional `startDate` and `endDate`. A missing `startDate` SHALL mean no lower bound, and a missing `endDate` SHALL mean the server's local today. Both bounds SHALL be inclusive and SHALL select by receipt date. A `startDate` later than `endDate` SHALL return 400 with the `detail` "startDate must be before or equal to endDate". Records in the recycle bin SHALL be excluded.

#### Scenario: Reversed range
- **WHEN** a client requests `startDate=2025-03-01&endDate=2025-02-01`
- **THEN** the server returns 400 with a `detail` saying startDate must be before or equal to endDate

#### Scenario: Same-day range
- **WHEN** a client requests `startDate=2025-03-01&endDate=2025-03-01`
- **THEN** the server returns 200 and counts only receipts dated 2025-03-01

#### Scenario: Trashed receipt
- **WHEN** a receipt dated inside the range is in the recycle bin
- **THEN** its transactions do not count toward any dashboard figure

### Requirement: Summary figures
`GET /api/dashboard/summary` SHALL return `totalReceipts` (receipts in the range), `totalSpent` (the sum of their transaction amounts) and `averageTripAmount` (`totalSpent` over `totalReceipts`, rounded to 2 places, halves away from zero). With no receipts in the range, every number SHALL be 0 and both `mostUsedAccount` and `mostUsedCategory` names SHALL be null.

#### Scenario: Two trips
- **WHEN** the range holds two receipts whose transactions total $30.00 and $15.01
- **THEN** the summary returns `totalReceipts` 2, `totalSpent` 45.01 and `averageTripAmount` 22.51

#### Scenario: Empty range
- **WHEN** no receipts fall in the range
- **THEN** the summary returns 0 for every count and amount, and null names for `mostUsedAccount` and `mostUsedCategory`

### Requirement: Most used account in the summary
`mostUsedAccount` SHALL name the account with the most transactions in the range, counted through each transaction's card, with that count. Transactions SHALL be grouped by account name, so two accounts with the same name count as one. When two names tie, either MAY be returned.

#### Scenario: Busiest account
- **WHEN** cards of "Household Visa" carry 9 transactions in the range and cards of "Amex" carry 4
- **THEN** `mostUsedAccount` is "Household Visa" with count 9

#### Scenario: Same-named accounts
- **WHEN** two different accounts are both named "Checking", with 3 and 4 transactions
- **THEN** `mostUsedAccount` is "Checking" with count 7

### Requirement: Non-category totals ignore currency
The summary amounts, spending over time, spending by account and spending by store SHALL add transaction amounts without regard to currency. These figures are outside the `category-reporting` rule that currencies are never summed.

#### Scenario: Two currencies in one range
- **WHEN** the range holds a $50 USD transaction and a $20 CAD transaction
- **THEN** `totalSpent` is 70

### Requirement: Top category in the summary
`mostUsedCategory` SHALL name the top-level item type with the most purchases in the range, with its purchase count. It SHALL use the `categoryView` given (`asClassified` by default, or `currentHierarchy`), as `category-reporting` defines. Only classified purchases SHALL count. Ties SHALL go to the name that sorts first in ordinal order. Any other `categoryView` SHALL return 400 with the `detail` "categoryView must be asClassified or currentHierarchy".

#### Scenario: Tie on purchase count
- **WHEN** "Grocery" and "Household" each have 4 purchases in the range and no root has more
- **THEN** `mostUsedCategory` is "Grocery" with count 4

#### Scenario: Unknown view
- **WHEN** a client requests the summary with `categoryView=latest`
- **THEN** the server returns 400 with a `detail`

#### Scenario: No item types
- **WHEN** every item in the range is unclassified
- **THEN** `mostUsedCategory` has a null name and count 0

### Requirement: Spending over time
`GET /api/dashboard/spending-over-time` SHALL return `buckets`, each with a `period` label and the summed transaction `amount` for that period. `granularity` SHALL be `daily`, `monthly` (default), `quarterly` or `yearly`, ignoring case; any other value SHALL return 400 with a `detail`. Labels SHALL be `YYYY-MM-DD`, `YYYY-MM`, `YYYY Qn` or `YYYY`. Buckets SHALL be in ascending order and SHALL include only periods that have spending.

#### Scenario: Quarterly labels
- **WHEN** a client requests quarterly spending for receipts dated 2025-02-10 and 2025-05-03
- **THEN** the buckets are "2025 Q1" and "2025 Q2", in that order

#### Scenario: Gap months are omitted
- **WHEN** there is spending in January and March but none in February, and the client requests monthly buckets
- **THEN** the response holds buckets for January and March only

#### Scenario: Unknown granularity
- **WHEN** a client requests `granularity=weekly`
- **THEN** the server returns 400 with a `detail` naming daily, monthly, quarterly and yearly

### Requirement: Spending by category endpoint
`GET /api/dashboard/spending-by-category` SHALL return category buckets for the range, as `category-reporting` defines. It SHALL accept `limit` from 1 to 100 (default 10), `categoryView`, `rollup` (`assignedCategory` by default, or `root`), `categoryId`, `knowledgeCutoff` and `capturedCurrentRevisionId`. Items SHALL be ordered by amount, largest first, and cut to `limit`. The response SHALL carry its `view`, `rollup`, `assignmentSelection`, `currentRevisionId` and `knowledgeCutoff`.

#### Scenario: Limit out of range
- **WHEN** a client requests `limit=101`
- **THEN** the server returns 400 with the `detail` "limit must be between 1 and 100"

### Requirement: Category percentages
Each spending-by-category item's `percentage` SHALL be its share of all spending in its own currency in the range. It SHALL be computed before the limit is applied and rounded to 2 decimal places.

#### Scenario: Share counts buckets beyond the limit
- **WHEN** USD spending is $60 Dairy, $30 Bakery and $10 Snacks, and the client requests `limit=1`
- **THEN** the response holds only Dairy, with `percentage` 60

### Requirement: Category input validation
The spending-by-category endpoint SHALL return 400 with a `detail` for each of these inputs: an unknown `categoryView` or `rollup`; a `knowledgeCutoff` that is not an ISO UTC timestamp ending in `Z`; an all-zero `categoryId` or `capturedCurrentRevisionId`; a `capturedCurrentRevisionId` sent without `currentHierarchy`; and a `capturedCurrentRevisionId` that names no taxonomy revision.

#### Scenario: Unknown rollup
- **WHEN** a client sends `rollup=leaf`
- **THEN** the server returns 400 with the `detail` "rollup must be assignedCategory or root"

#### Scenario: Pinned revision with the wrong view
- **WHEN** a client sends `capturedCurrentRevisionId` with `categoryView=asClassified`
- **THEN** the server returns 400 with the `detail` "capturedCurrentRevisionId requires currentHierarchy"

#### Scenario: Cutoff without Z
- **WHEN** a client sends `knowledgeCutoff=2025-03-01T00:00:00+01:00`
- **THEN** the server returns 400 with a `detail` asking for an ISO UTC timestamp with a Z suffix

### Requirement: Spending by account
`GET /api/dashboard/spending-by-account` SHALL group the range's transactions by the current parent account of each transaction's card. Each item SHALL carry `accountId`, `accountName`, `amount` and `percentage`. `percentage` SHALL be the item's share of the range total, rounded to 2 decimal places, and 0 when the total is 0. Items SHALL be ordered by amount, largest first. Transactions on every card of a merged account SHALL roll up into that account.

#### Scenario: Merged account
- **WHEN** cards "Visa 1234" and "Visa 5678" both now belong to the account "Household Visa", with $40 and $10 of transactions
- **THEN** the response has one item "Household Visa" with amount 50 and percentage 100

#### Scenario: No transactions
- **WHEN** the range holds no transactions
- **THEN** the response has an empty `items` list

### Requirement: Spending by store
`GET /api/dashboard/spending-by-store` SHALL group the range's receipts by `location`. Each item SHALL carry `location`, `visitCount` (the number of receipts), `totalAmount` (the sum of their transaction amounts) and `averagePerVisit` (`totalAmount` divided by `visitCount`, rounded to 2 decimal places). Items SHALL be ordered by `totalAmount`, largest first. Every store in the range SHALL be returned; the endpoint has no limit. A location stored as an empty string SHALL form its own "" group.

#### Scenario: Two visits to one store
- **WHEN** the range holds two receipts at "Costco" with transactions of $100 and $50
- **THEN** the response has a "Costco" item with `visitCount` 2, `totalAmount` 150 and `averagePerVisit` 75

### Requirement: Earliest receipt year
`GET /api/dashboard/earliest-receipt-year` SHALL return the year of the oldest receipt not in the recycle bin. When there are no receipts, it SHALL return the current year by the server's local clock.

#### Scenario: Oldest receipt
- **WHEN** the oldest live receipt is dated 2019-06-14
- **THEN** the response is `{ "year": 2019 }`

#### Scenario: Empty system
- **WHEN** there are no live receipts and the server's local date is in 2026
- **THEN** the response is `{ "year": 2026 }`

### Requirement: Dashboard date range in the URL
The Dashboard page SHALL keep its date range in the `startDate` and `endDate` URL parameters. With neither parameter present, it SHALL show the trailing month: one month before today through today. A malformed, reversed or one-sided range SHALL fall back to the trailing 12 months. The "All" preset SHALL write `startDate=all` and SHALL request no date bounds, so a reload keeps it. The page header SHALL show the range as "start → end", or "All time" when it is unbounded.

#### Scenario: First visit
- **WHEN** a person opens `/` on 2026-12-06 with no date parameters
- **THEN** the dashboard shows 2026-11-06 through 2026-12-06

#### Scenario: Malformed range
- **WHEN** a person opens `/?startDate=yesterday` on 2026-12-06
- **THEN** the dashboard shows 2025-12-06 through 2026-12-06

#### Scenario: All time survives reload
- **WHEN** a person picks "All" and reloads the page
- **THEN** the URL holds `startDate=all`, the header reads "All time" and no date bounds are sent

### Requirement: Date range presets
The date range selector SHALL offer 1M, 3M, 1Y and 5Y (trailing, ending today), MTD, QTD, YTD, All, and a Year dropdown. The Year dropdown SHALL list each year from the current one down to the earliest receipt year; choosing one SHALL select 1 January to 31 December. The selector SHALL highlight the preset that matches the current range, even one from a link, and SHALL show any other range as "start - end". On narrow screens the presets SHALL collapse into one dropdown.

#### Scenario: Pick a year
- **WHEN** the earliest receipt year is 2021 and a person picks 2023 in the Year dropdown
- **THEN** the range becomes 2023-01-01 through 2023-12-31 and the dropdown shows 2023

#### Scenario: Shared link matches a preset
- **WHEN** a person opens a link whose range equals today's year-to-date range
- **THEN** the YTD preset is highlighted

### Requirement: Summary cards
The Dashboard SHALL show four cards: Total receipts, Total spent, Avg trip and Top category. Top category SHALL show the summary's `mostUsedCategory` name with "N purchases" beneath it, or "—" when there is none. The cards SHALL show a loading state while the summary loads, and SHALL keep the previous figures while a new range loads.

#### Scenario: Top category card
- **WHEN** the summary returns `mostUsedCategory` "Grocery" with count 12
- **THEN** the Top category card shows "Grocery" and "12 purchases"

#### Scenario: No top category
- **WHEN** the summary returns a null `mostUsedCategory` name
- **THEN** the Top category card shows "—"

### Requirement: Spending over time chart
The Spending Over Time chart SHALL pick its granularity from the range: daily for 93 days or fewer, monthly for 730 days or fewer, and yearly for longer or unbounded ranges. Day, Month, Quarter and Year buttons SHALL override that choice while the page stays open. A Trendline toggle, on by default, SHALL draw a rolling average over a 3-, 6- or 12-period window (3 by default). With no buckets, the chart SHALL show its empty state.

#### Scenario: Short range is daily
- **WHEN** the range is 2026-11-06 through 2026-12-06
- **THEN** the chart requests daily buckets

#### Scenario: Override
- **WHEN** a person presses Quarter
- **THEN** the chart requests quarterly buckets, and the Quarter button is shown as selected

### Requirement: Dashboard category view selector
The Dashboard SHALL offer a Category view selector with "As recorded" (`asClassified`) and "Current category hierarchy" (`currentHierarchy`), kept in the `categoryView` URL parameter. Top category and the Spending by Category widget SHALL both follow it, as `category-reporting` requires.

#### Scenario: Switch view
- **WHEN** a person picks "Current category hierarchy"
- **THEN** the URL holds `categoryView=currentHierarchy`, and Top category and the category widget refetch in that view

### Requirement: Spending by category widget
The Spending by Category widget SHALL show up to the 100 largest category buckets in the range, with one donut per currency. A currency with more than 5 buckets SHALL show its 4 largest plus one "Other" slice, while the list below names every bucket. A bucket with no path SHALL be labelled by state, such as "Unclassified". When any bucket is neither classified nor unclassified, the widget SHALL show "Partial category history · unresolved amounts included".

#### Scenario: Seven buckets in one currency
- **WHEN** USD has 7 category buckets
- **THEN** the USD donut shows 4 named slices and an "Other" slice holding the remaining 3, and the list shows all 7

### Requirement: Spending by category widget failure
If the spending-by-category request fails, the widget SHALL show "Category spending could not be loaded." with a Retry button that repeats the request.

#### Scenario: Load failure
- **WHEN** the spending-by-category request fails
- **THEN** the widget shows "Category spending could not be loaded." and a Retry button that repeats the request

### Requirement: Account and store widgets
The Spending by Account widget SHALL draw a horizontal bar per account, largest first. The Spending by Store widget SHALL draw the 10 largest stores as bars, and below them a table of every store with Location, Visits, Total and Avg/Visit columns. With no stores in the range, the store widget SHALL show "No store data".

#### Scenario: Many stores
- **WHEN** the range holds spending at 14 stores
- **THEN** the bar chart shows the 10 largest and the table lists all 14

### Requirement: Links and recent receipts
The Dashboard SHALL link to Reports with the current `categoryView`, `startDate` and `endDate` carried in the link. It SHALL offer a New receipt button that opens `/receipts/new`. A Recent strip SHALL show the 4 latest receipts by date, each linking to its receipt, with a See all link to `/receipts`. With no receipts, the strip SHALL show "No receipts yet" and a New receipt link.

#### Scenario: Reports link keeps the view
- **WHEN** the dashboard shows `currentHierarchy` for 2026-01-01 through 2026-06-30 and the person follows the Reports link
- **THEN** Reports opens with `categoryView=currentHierarchy`, `startDate=2026-01-01` and `endDate=2026-06-30`

### Requirement: Dashboard refreshes after changes
The Dashboard SHALL refetch its figures when a receipt, receipt item, transaction, adjustment, account or card changes, whether the change was made in this browser or reported in real time from another session. It SHALL also refetch after a backup restore or an Empty Trash purge.

#### Scenario: Receipt saved elsewhere
- **WHEN** another session saves a new receipt dated today while the Dashboard is open on the trailing month
- **THEN** the summary and charts refetch and include the new receipt
