# accounts-and-cards Specification

## Purpose

Defines the payment-source library: logical accounts, the physical cards that belong to them, and the card merge that folds one account's cards into another. It covers the `/api/accounts`, `/api/cards` and `/api/transaction-accounts` endpoints, the Accounts and Cards pages, the merge dialog and the card picker in transaction forms. Linking an account to a YNAB account belongs to `ynab-connection`; the merge only decides which existing link survives. Receipts and transactions themselves belong to `receipt-records`, and the audit trail to `change-audit-log`.

## Requirements

### Requirement: Account and card records
An account SHALL have an `id`, a `name` and an `isActive` flag. A card SHALL have an `id`, a `cardCode`, a `name`, an `isActive` flag and an `accountId` naming exactly one account. A transaction SHALL belong to an account only through its card. Names and card codes SHALL NOT need to be unique.

#### Scenario: Two cards with the same code
- **WHEN** a caller creates two cards with `cardCode` "1234" on different accounts
- **THEN** both are created with 200

#### Scenario: Card shows its account
- **WHEN** a caller reads a card that belongs to account "Chase Sapphire"
- **THEN** the response carries that account's id in `accountId`

### Requirement: Any authenticated caller manages accounts and cards
Every route under `/api/accounts`, `/api/cards` and `/api/transaction-accounts` SHALL require an authenticated caller, by JWT or API key. Reads, creates and updates SHALL need no role. Deleting an account, deleting a card, merging cards and previewing a merge SHALL require the Admin role; any other caller SHALL receive 403. An unauthenticated caller SHALL receive 401.

#### Scenario: User edits a card
- **WHEN** a caller with only the User role renames a card
- **THEN** the server returns 204

#### Scenario: User deletes a card
- **WHEN** a caller with only the User role sends `DELETE /api/cards/{id}`
- **THEN** the server returns 403 and the card is unchanged

### Requirement: Paged account and card lists
`GET /api/accounts` and `GET /api/cards` SHALL return `{ data, total, offset, limit }`. `offset` SHALL default to 0 and `limit` to 50. A negative `offset` SHALL return 400 with `detail` "offset must be >= 0". A `limit` outside 1 to 500 SHALL return 400 with `detail` "limit must be between 1 and 500".

#### Scenario: Default page
- **WHEN** a caller sends `GET /api/accounts` with no parameters and 70 accounts exist
- **THEN** the response has 50 accounts in name order, `total` 70, `offset` 0 and `limit` 50

#### Scenario: Limit too large
- **WHEN** a caller sends `GET /api/accounts?limit=501`
- **THEN** the server returns 400 with `detail` "limit must be between 1 and 500"

### Requirement: List sorting
Accounts SHALL sort by `name` or `isActive`, and cards by `cardCode`, `name` or `isActive`, with column names matched without regard to case. Any other `sortBy` SHALL return 400 with a `detail` listing the allowed columns. A `sortDirection` other than `asc` or `desc` SHALL return 400. Without `sortBy`, rows SHALL be ordered by name, then by id.

#### Scenario: Unknown sort column
- **WHEN** a caller sends `GET /api/cards?sortBy=accountId`
- **THEN** the server returns 400 with a `detail` that lists the allowed columns

#### Scenario: Case-insensitive column
- **WHEN** a caller sends `GET /api/cards?sortBy=CARDCODE&sortDirection=desc`
- **THEN** cards are returned in descending card-code order

### Requirement: List filters
`isActive=true` or `isActive=false` SHALL limit a list to active or inactive rows; omitting it SHALL return both. `q` SHALL keep rows whose name contains the trimmed text, ignoring case. For cards, `q` SHALL also match the card code. A blank `q` SHALL not filter. `total` SHALL count the filtered rows.

#### Scenario: Search by card code
- **WHEN** a caller sends `GET /api/cards?q=4321` and one card has code "4321" and name "Everyday"
- **THEN** that card is returned and `total` is 1

#### Scenario: Inactive only
- **WHEN** a caller sends `GET /api/accounts?isActive=false`
- **THEN** only inactive accounts are returned

### Requirement: Read one account, card or account's cards
`GET /api/accounts/{id}` and `GET /api/cards/{id}` SHALL return the record with 200, or a bodiless 404 when it does not exist. `GET /api/accounts/{id}/cards` SHALL return every card of that account, active and inactive, ordered by name. It SHALL return a bodiless 404 when the account does not exist, and an empty list when the account has no cards.

#### Scenario: Account with no cards
- **WHEN** a caller sends `GET /api/accounts/{id}/cards` for an existing account with no cards
- **THEN** the server returns 200 with an empty list

#### Scenario: Missing account
- **WHEN** a caller sends `GET /api/accounts/{id}/cards` for an id that does not exist
- **THEN** the server returns 404 with no body

### Requirement: Create accounts and cards
`POST /api/accounts` and `POST /api/cards` SHALL create one record and return it with 200. `POST /api/accounts/batch` and `POST /api/cards/batch` SHALL create every record in the list and return them all with 200. `isActive` SHALL default to true.

#### Scenario: Create a card
- **WHEN** a caller posts a card with code "1234", name "Everyday" and an existing `accountId`
- **THEN** the server returns 200 with the new card's `id` and `isActive` true

### Requirement: Account and card field rules
An account SHALL need a non-blank `name`. A card SHALL need a non-blank `cardCode`, a non-blank `name` and a non-empty `accountId`. An update SHALL also need a non-empty `id`. A failed rule SHALL return 400 with a validation problem whose `errors` name each field, and nothing in the request SHALL be written. An empty batch SHALL return 400.

#### Scenario: Blank account name
- **WHEN** a caller posts an account with name "   "
- **THEN** the server returns 400 with error "Name must not be empty." and creates nothing

#### Scenario: One bad item in a batch
- **WHEN** a caller posts three cards to `/api/cards/batch` and the second has an empty `cardCode`
- **THEN** the server returns 400 with an error at `[1].CardCode`, and none of the three cards is created

### Requirement: A card's account must exist
Creating or updating a card, singly or in a batch, SHALL return 400 with `detail` "Account {accountId} does not exist." when its `accountId` names no account. In a batch, the first missing account SHALL be named and nothing SHALL be written. An inactive account SHALL be accepted.

#### Scenario: Unknown account on create
- **WHEN** a caller creates a card whose `accountId` names no account
- **THEN** the server returns 400 with `detail` "Account {accountId} does not exist." and no card is created

#### Scenario: Inactive account
- **WHEN** a caller creates a card on an inactive account
- **THEN** the card is created with 200

### Requirement: Update accounts and cards
`PUT /api/accounts/{id}` and `PUT /api/cards/{id}` SHALL replace the record's fields and return 204. The route id SHALL win over any id in the body. `PUT /api/accounts/batch` and `PUT /api/cards/batch` SHALL update every listed record by the id in each body and return 204. A record that does not exist SHALL return a bodiless 404. In a batch, one missing id SHALL fail the whole batch and change nothing.

#### Scenario: Mismatched body id
- **WHEN** a caller sends `PUT /api/accounts/A` with a body whose `id` is B
- **THEN** account A is updated and account B is unchanged

#### Scenario: Batch with a missing id
- **WHEN** a caller sends `PUT /api/cards/batch` with two cards and the second does not exist
- **THEN** the server returns 404 and neither card changes

### Requirement: Moving a card by editing it
Updating a card with a different existing `accountId` SHALL move the card, and every transaction on it, to that account. It SHALL NOT check whether the old account is left without cards, and SHALL NOT delete the old account.

#### Scenario: Move the last card
- **WHEN** a caller updates account A's only card to belong to account B
- **THEN** the card and its transactions now belong to B, and account A still exists with no cards

### Requirement: Deleting an account
`DELETE /api/accounts/{id}` SHALL permanently delete an account that no card references and return 204. When any card references it, the server SHALL return 409 with `detail` "Cannot delete — {n} card(s) reference this account" and a `cardCount` extension, and the account SHALL remain. A missing account SHALL return a bodiless 404.

#### Scenario: Account still has cards
- **WHEN** an Admin deletes an account that 2 cards reference
- **THEN** the server returns 409 with `detail` "Cannot delete — 2 card(s) reference this account" and `cardCount` 2

#### Scenario: Empty account
- **WHEN** an Admin deletes an account with no cards
- **THEN** the server returns 204 and the account is gone

### Requirement: Deleting a card
`DELETE /api/cards/{id}` SHALL permanently delete a card that no transaction references and return 204. Transactions in the trash SHALL count as references. When any exist, the server SHALL return 409 with `detail` "Cannot delete — {n} transaction(s) reference this card" and a `transactionCount` extension, and the card SHALL remain. A missing card SHALL return a bodiless 404.

#### Scenario: Only trashed transactions
- **WHEN** an Admin deletes a card whose only transaction is in the trash
- **THEN** the server returns 409 with `transactionCount` 1 and the card remains

### Requirement: Changes are announced and audited
Each successful create, update and delete of an account or card SHALL publish a realtime change for that entity type and ids to connected clients. A batch SHALL publish one bulk change. Each change SHALL be written to the change audit log (see `change-audit-log`). A request that fails SHALL publish nothing.

#### Scenario: Batch create
- **WHEN** a caller creates 3 accounts with `POST /api/accounts/batch`
- **THEN** one bulk "created" change naming the 3 account ids is published

### Requirement: Card merge request
`POST /api/cards/merge` SHALL take `targetAccountId`, `sourceCardIds` and an optional `ynabMappingWinnerAccountId`. Duplicate card ids SHALL count once. An empty `sourceCardIds` SHALL return 400. An empty-GUID target SHALL return 400 with `detail` "Target account id cannot be empty.". A target account or any listed card that does not exist SHALL return a bodiless 404. Nothing SHALL be written when the request is rejected.

#### Scenario: No cards
- **WHEN** an Admin posts a merge with an empty `sourceCardIds`
- **THEN** the server returns 400

#### Scenario: Unknown card
- **WHEN** an Admin posts a merge listing a card id that does not exist
- **THEN** the server returns 404 with no body and nothing changes

### Requirement: A source account merges whole or not at all
A source account SHALL be the current account of a listed card, other than the target. Every card of every source account SHALL be listed. Otherwise the merge SHALL return 400 with `detail` "Source account would be partially merged: all of its cards must be included in the merge, or none." and change nothing. One listed card SHALL be enough.

#### Scenario: Single-card account
- **WHEN** an Admin merges account B's only card into account A
- **THEN** the merge succeeds with `cardsMoved` 1 and `accountsRemoved` 1

#### Scenario: Card left behind
- **WHEN** account B has cards X and Y and an Admin merges only X into account A
- **THEN** the server returns 400 with the partial-merge `detail` and nothing changes

### Requirement: Merge effect
A merge SHALL move every listed card to the target, and all their transactions, trashed ones included, follow. It SHALL then permanently delete each source account. A failed merge SHALL change nothing. The response SHALL be 200 with `accountsRemoved`, `cardsMoved` and `transactionsRepointed`. `cardsMoved` SHALL count only cards not already on the target. `transactionsRepointed` SHALL count every transaction on the source accounts' cards.

#### Scenario: Two accounts into one
- **WHEN** an Admin merges account B's 2 cards (5 transactions, 1 of them trashed) into account A
- **THEN** the response is `cardsMoved` 2, `transactionsRepointed` 5, `accountsRemoved` 1, and account B no longer exists

#### Scenario: Target cards listed too
- **WHEN** an Admin lists account B's only card and one card already on target A
- **THEN** `cardsMoved` is 1

### Requirement: Merge audit and notification
A merge that changes something SHALL write one `Merge` audit entry per source account, with `mergedIntoAccountId`, `mergedCardIds` and `movedTransactionCount`. It SHALL write one for the target, with `mergedFromAccountIds`, `mergedCardIds` and `movedTransactionCount`. It SHALL publish one bulk "updated" card change naming the listed card ids.

#### Scenario: Audit per source
- **WHEN** a merge folds account B (3 transactions) and account C (4 transactions) into A
- **THEN** B's audit entry records `movedTransactionCount` 3, C's records 4, and A's records 7

### Requirement: A merge that changes nothing says so
When every listed card already belongs to the target, the merge SHALL return 200 with `accountsRemoved`, `cardsMoved` and `transactionsRepointed` all 0. It SHALL write nothing, audit nothing and publish no change.

#### Scenario: Cards already on target
- **WHEN** an Admin merges two cards that already belong to the target account
- **THEN** the server returns 200 with all three counts 0 and publishes no change

### Requirement: YNAB links during a merge
The merge SHALL consider the YNAB account links of the source accounts and the target, grouped by YNAB budget. In a budget whose links all point at one YNAB account, the target's link SHALL be kept when it has one, otherwise one source link SHALL move to the target. Every other link in that budget SHALL be removed. Budgets SHALL be settled independently, so a choice in one budget SHALL never remove a link in another.

#### Scenario: Only a source is linked
- **WHEN** source account B is linked to YNAB account "Checking" and target A has no link in that budget
- **THEN** after the merge, A is linked to "Checking"

#### Scenario: Two budgets
- **WHEN** B is linked in budget 1 and A is linked in budget 2
- **THEN** after the merge, A keeps both links

### Requirement: Conflicting YNAB links
A budget SHALL conflict when the involved accounts link to more than one YNAB account in it. With one conflicting budget and no `ynabMappingWinnerAccountId`, the merge SHALL return 409 and change nothing. The body SHALL be plain JSON with `message` and `conflicts`, not a problem document, and has no `detail`. Each conflict SHALL carry `accountId`, `accountName`, `ynabBudgetId`, `ynabAccountId` and `ynabAccountName`. A conflicting link added after the preview SHALL still yield 409.

#### Scenario: Conflict without a winner
- **WHEN** A links to "Checking" and B links to "Savings" in the same budget, and an Admin merges B into A with no winner
- **THEN** the server returns 409 with both links in `conflicts`, and nothing changes

### Requirement: Choosing the winning YNAB link
A `ynabMappingWinnerAccountId` SHALL keep that account's link in the conflicting budget, move it to the target and remove the others there. A winner with no link in the conflicting budget SHALL return 400 with `detail` "Winner account id must match one of the accounts involved in the merge.". A winner given when nothing conflicts SHALL be ignored.

#### Scenario: Resubmit with a winner
- **WHEN** the Admin resubmits the conflicting merge with `ynabMappingWinnerAccountId` set to B
- **THEN** the merge succeeds and A is linked to "Savings"

#### Scenario: Winner outside the merge
- **WHEN** the winner names an account that has no link in the conflicting budget
- **THEN** the server returns 400 and nothing changes

### Requirement: Conflicts in several budgets
When the involved accounts conflict in more than one YNAB budget, the merge and its preview SHALL return 400 with `detail` "Merge cannot resolve conflicting mappings in multiple YNAB budgets at once. Delete obsolete mappings until only one budget has a conflict, then retry.". Nothing SHALL change.

#### Scenario: Two conflicting budgets
- **WHEN** the involved accounts conflict in two budgets
- **THEN** the server returns 400 with the multiple-budgets `detail`, whether or not a winner is given

### Requirement: Merge preview
`POST /api/cards/merge/preview` SHALL apply the same rules as the merge, return the same 400 and 404 results, and write nothing. It SHALL return 200 with `accountsToRemove` (id and name), `cardsToMove`, `transactionsToRepoint` (live), `trashedTransactionsToRepoint`, `ynabMappingsToMove`, `survivingYnabMapping` and `conflicts`. `survivingYnabMapping` SHALL be set only when exactly one link moves to the target. Where the merge would return 409, the preview SHALL return 200 with `conflicts` filled.

#### Scenario: Preview with trashed history
- **WHEN** an Admin previews merging account B (4 live and 2 trashed transactions) into A
- **THEN** the preview reports `transactionsToRepoint` 4, `trashedTransactionsToRepoint` 2 and `accountsToRemove` [B], and nothing changes

#### Scenario: Preview of a conflict
- **WHEN** an Admin previews a merge that would return 409
- **THEN** the preview returns 200 with the conflicting links in `conflicts`

### Requirement: Preview into a new account
The preview's `targetAccountId` MAY be omitted, null or the empty GUID. That SHALL mean a new, empty account, so every listed card's account counts as a source. The whole-or-nothing and YNAB rules SHALL still apply. A preview where nothing would change SHALL return zero counts.

#### Scenario: New-account preview
- **WHEN** an Admin previews merging cards from accounts B and C with no target
- **THEN** both B and C appear in `accountsToRemove`

### Requirement: Transaction accounts lookup
`GET /api/transaction-accounts` SHALL take exactly one of `transactionId` or `receiptId`. With `transactionId`, it SHALL return a list holding that transaction and its account, or an empty list when it is missing or trashed. With `receiptId`, it SHALL return each live transaction of the receipt with its account, in id order. Both SHALL return 400 with `detail` "Provide either transactionId or receiptId, not both.". Neither SHALL return 400 with a `detail` saying one is required.

#### Scenario: Unknown transaction
- **WHEN** a caller sends `GET /api/transaction-accounts?transactionId={id}` for a missing transaction
- **THEN** the server returns 200 with an empty list

#### Scenario: Both filters
- **WHEN** a caller sends both `transactionId` and `receiptId`
- **THEN** the server returns 400 with `detail` "Provide either transactionId or receiptId, not both."

#### Scenario: No filter
- **WHEN** a caller sends `GET /api/transaction-accounts` with neither parameter
- **THEN** the server returns 400 with `detail` "Either transactionId or receiptId query parameter is required."

### Requirement: Accounts page list
The Accounts page SHALL list accounts a page at a time, sortable by Name or Status, with Active, Inactive and All tabs. Active SHALL be the default tab, and the browser SHALL remember the choice. A search box SHALL filter the rows on the current page by name. Each row SHALL have a switch that sets the account active or inactive, a Receipts link to `/receipts?accountId={id}`, an Edit button and an expander.

#### Scenario: Deactivate from the list
- **WHEN** a person turns off the switch on account "Old Visa" while the Active tab is shown
- **THEN** the account is saved with `isActive` false

#### Scenario: Remembered tab
- **WHEN** a person picks the All tab and later reopens the Accounts page
- **THEN** the All tab is selected

### Requirement: Account cards expander
Expanding an account row SHALL list that account's cards with code, name and an "Inactive" badge where it applies. An account with no cards SHALL show "No cards linked to this account yet.". A failed load SHALL show "This account’s cards are unavailable. Any cards shown are last known." with a retry.

#### Scenario: No cards
- **WHEN** a person expands an account that has no cards
- **THEN** the row shows "No cards linked to this account yet."

### Requirement: Account forms
"New account" SHALL open a Create Account form that needs a name and has an Active checkbox. Edit SHALL open the same form filled in. The edit form SHALL show Delete only to Admins, behind a confirmation dialog titled "Delete Account?". A 409 on delete SHALL show the server's `detail` in a toast, and the account SHALL stay listed.

#### Scenario: Delete refused
- **WHEN** an Admin confirms Delete on an account that 1 card references
- **THEN** a toast shows "Cannot delete — 1 card(s) reference this account" and the account stays listed

#### Scenario: Non-admin edit form
- **WHEN** a User opens an account's edit form
- **THEN** no Delete button is shown

### Requirement: Cards page list
The Cards page SHALL list cards a page at a time with columns Card Code, Name, Account, Status and Related, sortable by Card Code, Name or Status. It SHALL have Active, Inactive and All tabs, with Active the remembered default. Search SHALL filter the current page by name and card code. Each row SHALL have a selection checkbox, an active switch, a Receipts link to `/receipts?cardId={id}` and an Edit button.

#### Scenario: Search by code
- **WHEN** a person types "4321" in the card search
- **THEN** only cards on the current page whose code or name matches stay visible

### Requirement: Card forms
"New card" SHALL open a Create Card form that needs a card code, a name and an account chosen from active accounts. Edit SHALL open the same form filled in. Delete SHALL be shown only to Admins, behind a confirmation dialog titled "Delete Card?". A 409 SHALL show the server's `detail` in a toast.

#### Scenario: Card delete refused
- **WHEN** an Admin confirms Delete on a card with 3 transactions
- **THEN** a toast shows "Cannot delete — 3 transaction(s) reference this card"

#### Scenario: Missing account
- **WHEN** a person submits the card form without choosing an account
- **THEN** the form shows "Account is required" and sends nothing

### Requirement: Merge button
The Cards page SHALL show "Merge (n)", where n counts the selected cards. It SHALL be enabled for an Admin with at least one card selected. For anyone else it SHALL be disabled, and its tooltip and accessible name SHALL give the reason "Merging cards requires an administrator account.". The merge dialog SHALL never open for a non-admin.

#### Scenario: Non-admin
- **WHEN** a User selects two cards
- **THEN** "Merge (2)" is disabled and explains that merging requires an administrator account

### Requirement: Merge dialog guards
The dialog SHALL list the cards with their account names and let the Admin pick an existing active account or name a new one. Merge SHALL stay disabled until the selection is whole, would change something, and a preview for the exact cards, target and winner now chosen has succeeded; any change refetches it. A partly selected source account SHALL list its missing cards with an "Include the other n card(s)" button. A target already holding every card SHALL say there is nothing to merge.

#### Scenario: Include missing cards
- **WHEN** an Admin selects card X of account B, whose card Y is on another page, and opens the dialog
- **THEN** the dialog names Y under account B, Merge is disabled, and "Include the other 1 card" adds Y

#### Scenario: Nothing to merge
- **WHEN** the chosen target already holds the only selected card
- **THEN** the dialog says "This card already belongs to this account" and Merge is disabled

### Requirement: Merge dialog preview and result
A loaded preview SHALL show "This merge cannot be undone" with the cards moved, the transactions repointed, any trashed transactions repointed, the accounts "Deleted permanently" and any YNAB link kept. A 409 SHALL show "YNAB mapping conflict" with a "Keep which mapping?" choice, and the button SHALL read "Resubmit with resolution". Success SHALL close the dialog, clear the selection and show "Cards merged" with the counts. A merge that changes nothing SHALL show "Nothing to merge".

#### Scenario: Success toast
- **WHEN** a merge moves 2 cards, repoints 5 transactions and removes 1 account
- **THEN** the toast reads "Cards merged" with "2 cards moved, 5 transactions repointed, 1 empty account removed."

#### Scenario: Conflict
- **WHEN** the merge returns 409 with two conflicting links
- **THEN** the dialog lists both under "Keep which mapping?" and the button reads "Resubmit with resolution"

### Requirement: New-account merge target
In New account mode, the dialog SHALL preview against no target and create the account only when Merge is pressed. It SHALL check the preview again before merging. If the merge fails or the dialog closes, it SHALL delete the account it created, unless the merge landed on it. A retry SHALL reuse that account, renaming it if the name changed. A failed clean-up SHALL show "Couldn't remove the empty account created for this merge. You may need to delete it manually.".

#### Scenario: Abandoned after a conflict
- **WHEN** a New account merge returns 409 and the Admin closes the dialog
- **THEN** the empty account the dialog created is deleted

#### Scenario: Partial selection in New account mode
- **WHEN** the selection leaves a card behind on a source account
- **THEN** no account is created and Merge stays disabled

### Requirement: Card picker choices
A transaction form SHALL let a person pick a card directly, or first narrow by account, where "All accounts" means no narrowing. It SHALL offer only active accounts, and active cards on active accounts. The account and card the transaction had when the form opened SHALL stay available even if inactive. An inactive card SHALL be labelled "{name} (inactive)". Each card SHALL show its code and account name. Picking a card SHALL set the account to that card's account.

#### Scenario: Historical inactive card
- **WHEN** a person edits a transaction whose card has since been made inactive
- **THEN** that card is still offered, labelled with "(inactive)"

#### Scenario: Picking a card fills the account
- **WHEN** a person picks a card with "All accounts" selected
- **THEN** the account field is set to that card's account

### Requirement: Card picker messages
An account with no available cards SHALL show "This account has no active cards." with a "Create a card" link. A chosen card that no longer belongs to the chosen account SHALL show "The selected card no longer belongs to this account. Choose a card again." and SHALL block saving. Failed loads SHALL offer "Retry accounts" or "Retry cards".

#### Scenario: Card moved away
- **WHEN** the chosen card is moved to another account while the form is open
- **THEN** the form shows "The selected card no longer belongs to this account. Choose a card again." and does not save
