# app-shell Specification

## Purpose

The app shell is the client frame around every page: the route map, route-level guards, the sidebar, mobile tab bar and drawer, the top bar with breadcrumbs and user menu, keyboard shortcuts, command-palette navigation, appearance and per-browser preferences on the Settings page, error pages, the error boundary and loading indicators. It does not cover the signed-in guard, the must-reset-password redirect or what roles mean (`authentication`), purchase search inside the palette (`purchase-search`), the connection indicator's states (`realtime-updates`), or how failed API calls are turned into messages (`api-conventions`). Visual styling is out of scope.

## Requirements

### Requirement: Route map
The client SHALL serve `/login` and `/change-password` in the public layout, without the app frame. Every page route other than these and the error routes SHALL render inside the signed-in frame, behind the signed-in guard that `authentication` describes. `/error/500` and `/unauthorized` SHALL need no session. Any other path SHALL show the not-found page.

#### Scenario: Signed-in routes
- **WHEN** a signed-in admin opens any of `/`, `/accounts`, `/cards`, `/categories`, `/categories/cleanup`, `/classification`, `/receipts`, `/receipts/new`, `/receipts/{id}`, `/reports`, `/search`, `/api-keys`, `/security`, `/settings`, `/settings/ynab`, `/settings/envelopes`, `/ynab`, `/audit`, `/trash`, `/admin/users`, `/admin/backup`, `/admin/normalized-descriptions`, `/admin/category-assistance` or `/admin/restructure`
- **THEN** that page renders inside the signed-in frame

#### Scenario: Unknown path
- **WHEN** a user opens `/does-not-exist`
- **THEN** the not-found page is shown, whether or not the user is signed in

#### Scenario: Error page without a session
- **WHEN** a signed-out visitor opens `/error/500`
- **THEN** the server-error page is shown without a redirect to `/login`

### Requirement: Legacy redirects
The client SHALL replace old paths with their current ones. `/taxonomy` SHALL redirect to `/categories`, keeping its query string and hash. `/subcategories` SHALL redirect to `/categories`, dropping its query string and keeping its hash. `/item-templates` SHALL redirect to `/receipts`. Each redirect SHALL replace the history entry.

#### Scenario: Taxonomy link with a revision
- **WHEN** a user opens `/taxonomy?revision=abc#dairy`
- **THEN** the browser shows `/categories?revision=abc#dairy` and Back does not return to `/taxonomy`

#### Scenario: Subcategories link
- **WHEN** a user opens `/subcategories?category=1`
- **THEN** the browser shows `/categories` with no query string

### Requirement: Admin routes redirect non-admins
The routes `/categories/cleanup`, `/admin/category-assistance`, `/admin/restructure`, `/audit`, `/trash`, `/admin/users`, `/admin/backup` and `/admin/normalized-descriptions` SHALL render only for a user with the `Admin` role. Any other signed-in user SHALL be redirected to `/`, replacing the history entry. A user with no roles SHALL be treated as a non-admin.

#### Scenario: User opens the audit log
- **WHEN** a User-role user opens `/audit`
- **THEN** they are redirected to `/` and the audit page is not shown

### Requirement: Sidebar navigation
The signed-in frame SHALL show a primary navigation with the sections Workspace, Library, Account and Admin. The Admin section SHALL appear only for admins. At most one item SHALL be marked current with `aria-current="page"`: the item whose path most specifically matches the URL, compared without case. Dashboard SHALL match only `/` exactly. Receipts SHALL also own `/receipts/new` and `/receipts/{id}`.

#### Scenario: Section contents
- **WHEN** an admin views the sidebar
- **THEN** Workspace holds Dashboard, Receipts and Reports; Library holds Accounts, Cards, Classification, Envelopes, YNAB and YNAB Status; Account holds Settings, Security and API Keys
- **AND** Admin holds Category Assistance, Restructure Categories, Users, Audit, Trash, Backup & Restore and Normalized Descriptions

#### Scenario: Nested settings route
- **WHEN** the user is on `/settings/ynab`
- **THEN** only YNAB is marked current, not Settings

#### Scenario: Route without an entry
- **WHEN** the user is on `/search`
- **THEN** no sidebar item is marked current

#### Scenario: Non-admin sidebar
- **WHEN** a User-role user views the sidebar
- **THEN** the Admin section is not shown

### Requirement: Mobile navigation
On narrow screens the frame SHALL show a bottom tab bar with Home (`/`), Receipts (`/receipts`), New (`/receipts/new`) and Reports (`/reports`), plus a More button. Home SHALL be current only on `/`. New SHALL be current only on `/receipts/new`. Receipts SHALL be current on `/receipts` and receipt detail routes. More SHALL open a drawer with the sidebar's sections and current item, the connection indicator and a Logout button. Choosing a drawer link SHALL close it.

#### Scenario: New receipt tab
- **WHEN** the user is on `/receipts/new`
- **THEN** the New tab is current and the Receipts tab is not

#### Scenario: Drawer agrees with sidebar
- **WHEN** the user opens More on `/settings/envelopes`
- **THEN** the drawer marks Envelopes current, the same item the sidebar marks

### Requirement: Top bar and user menu
The signed-in frame SHALL show a "Skip to main content" link first, then a top bar with breadcrumbs, a "Search or jump to…" button that opens the command palette, the appearance control and a user menu labelled with the user's email. The user menu SHALL offer API Keys, Change password and Logout. Logout SHALL end the session and then go to `/login`, unless a new session started meanwhile. In release builds the frame SHALL show the app version and a link to its commit.

#### Scenario: Logout from the menu
- **WHEN** the user chooses Logout in the user menu
- **THEN** the session ends and the browser goes to `/login`

### Requirement: Breadcrumbs
The top bar SHALL show no breadcrumbs on `/`. On any other route it SHALL start with "Home" linking to `/`. A known route SHALL add its label. Other routes SHALL add one crumb per path segment in title case, with "ynab" shown as "YNAB" and a GUID shown as its last 12 characters. On `/reports?report={slug}` a final crumb SHALL name the report. The last crumb SHALL be text marked `aria-current="page"`; earlier crumbs SHALL be links.

#### Scenario: Known route
- **WHEN** the user is on `/trash`
- **THEN** the breadcrumbs read "Home / Recycle Bin"

#### Scenario: Receipt detail
- **WHEN** the user is on `/receipts/5c1d2e3f-0000-4000-8000-123456789abc`
- **THEN** the breadcrumbs read "Home / Receipts / 123456789abc"

#### Scenario: A report
- **WHEN** the user is on `/reports?report=category-trends`
- **THEN** the breadcrumbs read "Home / Reports / Category Trends"

### Requirement: Return to the last route
The client SHALL remember the last signed-in route with its query string in this browser. It SHALL NOT remember `/`, `/login`, `/change-password` or `/onboarding`. When the signed-in frame first mounts on exactly `/` with no query or hash, the client SHALL replace it with the remembered route. A remembered value that does not start with a single `/` SHALL be ignored. Later visits to `/` in the same page load SHALL NOT redirect.

#### Scenario: Reopen the app
- **WHEN** a user last viewed `/reports?report=out-of-balance` and later opens `/`
- **THEN** the client shows `/reports?report=out-of-balance`

#### Scenario: Brand link
- **WHEN** the user clicks the brand link to `/` during the same visit
- **THEN** the dashboard stays shown

#### Scenario: Unsafe stored value
- **WHEN** the stored route is `//evil.example`
- **THEN** the client stays on `/`

### Requirement: Global keyboard shortcuts
In the signed-in frame, `?` SHALL toggle the shortcuts help. Ctrl+K, or Command+K on Apple platforms, SHALL open the command palette. Shift+N SHALL ask the current page to create a new item. The chords G then D, G then R, and G then P SHALL go to `/`, `/receipts` and `/reports`. `?`, Shift+N and the G chords SHALL be ignored while focus is in an input, textarea or select. `?` and Ctrl+K SHALL be ignored while a dialog is open.

#### Scenario: Jump to receipts
- **WHEN** the user presses G and then R on the dashboard
- **THEN** the browser goes to `/receipts`

#### Scenario: Typing a question mark
- **WHEN** the user types "?" into a text field
- **THEN** the shortcuts help does not open

### Requirement: Shortcuts help
The shortcuts help SHALL be a dialog titled "Keyboard Shortcuts" that lists shortcuts in three groups: Global (`?`, Ctrl+K, Shift+N), List Navigation (j / ArrowDown, k / ArrowUp, Enter, Space / x, `/`, Delete, Ctrl+A) and Forms (Ctrl+Enter). On Apple platforms "Ctrl+" SHALL be shown as "Command+".

#### Scenario: Help on a Mac
- **WHEN** a user on macOS opens the shortcuts help
- **THEN** the palette shortcut reads "Command+K"

### Requirement: Command palette commands
The command palette SHALL list commands in the groups Create, Actions, Go to, Reports and Preferences. Admin-only commands SHALL be hidden from non-admins. A Create command for a list page SHALL open that page's create dialog, on the current page or after navigating there. Report commands SHALL open `/reports?report={slug}`. With no match the palette SHALL say "No matches. Try a different word or press Esc to close."

#### Scenario: Non-admin palette
- **WHEN** a User-role user opens the palette
- **THEN** "New User", "Export Backup", "Empty Trash", "Go to User Management", "Go to Audit Log", "Go to Trash", "Go to Backup & Restore", "Go to Restructure Categories" and "Go to Normalized Descriptions" are not listed

#### Scenario: Create from another page
- **WHEN** the user runs "New Card" while on the dashboard
- **THEN** the browser goes to `/cards` and the new-card dialog opens

### Requirement: Command palette recent and pinned
Running a command SHALL add it to a "Recent" list of at most 5, newest first. A user SHALL be able to pin and unpin a command. Pinned commands SHALL appear under "Pinned" and not again in their own group. Both lists SHALL be kept per browser and shown only while the search box is empty.

#### Scenario: Recent command
- **WHEN** the user runs "Go to Cards" and reopens the palette
- **THEN** "Go to Cards" appears first under Recent

#### Scenario: Pinned command
- **WHEN** the user pins "New Receipt"
- **THEN** it appears under Pinned and not in the Create group while the box is empty

### Requirement: Command palette entity jumps
While the search box has text, the palette SHALL also offer matching accounts, cards, categories, receipts and receipt items, and users for admins. Each group SHALL show 8 matches with a control to show the rest. Choosing a receipt or receipt item SHALL open its receipt; choosing another entity SHALL open its list page.

#### Scenario: Jump to a receipt
- **WHEN** the user types a store name and chooses a matching receipt
- **THEN** the palette closes and the browser goes to `/receipts/{id}`

### Requirement: Appearance
A user SHALL be able to choose a palette, Graphite or Paper, and a density, Compact, Comfortable or Spacious. The defaults SHALL be Graphite and Comfortable. The choice SHALL apply at once, SHALL be kept in this browser only, and SHALL be applied before the first paint on the next load. An unknown stored value SHALL fall back to the default. The choice SHALL be offered in the top bar, on the public layout, on the Settings page, and as palette commands.

#### Scenario: Switch palette
- **WHEN** the user chooses Paper in the top-bar appearance menu
- **THEN** the app switches to Paper and still uses Paper after a reload

#### Scenario: Corrupt storage
- **WHEN** the stored palette is "neon"
- **THEN** the app uses Graphite

### Requirement: Settings page
`/settings` SHALL have the tabs Appearance, Preferences and Export, chosen by the URL hash, such as `/settings#preferences`. An unknown or missing hash SHALL show Appearance. Changing tabs SHALL replace the URL hash without a new history entry. The Export tab SHALL link to the CSV reports and to API Keys, and SHALL show a Portable backup link to `/admin/backup` only to admins.

#### Scenario: Export links
- **WHEN** a user opens the Export tab
- **THEN** it links to Spending by Location, Spending by Normalized Description, Out of Balance, Duplicate Detection and Uncategorized Items, and to API Keys

#### Scenario: Deep link to a tab
- **WHEN** a user opens `/settings#export`
- **THEN** the Export tab is shown

#### Scenario: Non-admin export tab
- **WHEN** a User-role user opens the Export tab
- **THEN** the Portable backup section is not shown

### Requirement: Keyboard hint preference
The Preferences tab SHALL offer a "Keyboard hints" switch, on by default. Turning it off SHALL hide shortcut hints in the sidebar and the search button at once, but every shortcut SHALL keep working. The setting SHALL be kept in this browser and SHALL update other open tabs. If the browser refuses to store it, the change SHALL still apply to the current page.

#### Scenario: Hide hints
- **WHEN** the user turns Keyboard hints off
- **THEN** the sidebar stops showing "G D" next to Dashboard, and Ctrl+K still opens the palette

#### Scenario: Another tab
- **WHEN** the user turns hints off in one tab
- **THEN** a second open tab hides its hints too

### Requirement: Error pages
The not-found page SHALL show code 404, the heading "This page left the counter", a Back button and a Dashboard link. The server-error page at `/error/500` SHALL show code 500, the heading "The kitchen is closed", a "Try again" button that goes back one step and a Dashboard link. The page at `/unauthorized` SHALL show code 401, the heading "You need to sign in" and a "Sign in" link to `/login`.

#### Scenario: Not-found back button
- **WHEN** a user follows a broken link and presses Back on the not-found page
- **THEN** the browser returns to the previous page

#### Scenario: Error page titles
- **WHEN** each error page is shown
- **THEN** the document titles are "Page Not Found - Receipts", "Something broke - Receipts" and "Sign in required - Receipts"

### Requirement: First server error opens the error page
On the first 5xx response in a browser tab session, from a request that uses the default error policy, the client SHALL navigate to `/error/500`. Later 5xx responses in the same tab session SHALL show the toast "A server error occurred. Please try again." instead. A 5xx while already on `/error/500` SHALL do nothing. A new tab SHALL start with the error page again.

#### Scenario: Two failures
- **WHEN** two requests fail with 500 one after the other in the same tab
- **THEN** the first opens `/error/500` and the second shows a toast

### Requirement: Error boundary
A rendering error anywhere under the root layout SHALL replace the screen with an alert titled "Something went wrong", the text "An unexpected error occurred. Please try again.", the error message, a "Try Again" button that re-renders, and a "Go Home" button that loads `/`. The error SHALL be reported to Sentry.

#### Scenario: Component crash
- **WHEN** a page throws while rendering
- **THEN** the user sees "Something went wrong" with Try Again and Go Home

### Requirement: Loading indicators and page titles
While a route navigation is loading, the frame SHALL show a progress bar with a polite status that announces "Loading page…" to screen readers. Pages SHALL set the document title to "{page} - Receipts", or "Receipts" when the page gives no title.

#### Scenario: Navigation pending
- **WHEN** a navigation is in progress
- **THEN** a status element with "Loading page…" is present, and it is gone once the navigation completes
