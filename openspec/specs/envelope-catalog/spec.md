# envelope-catalog Specification

## Purpose

Defines the envelope library: creating, renaming, archiving and deleting envelopes, setting each item type's default envelope, and linking envelopes to YNAB categories in the selected budget. It covers the `/api/envelopes`, `/api/item-type-envelope-defaults` and `/api/ynab/envelope-mappings` endpoints, the Envelopes page (`/settings/envelopes`), the Envelope Mapping card on the YNAB settings page, and the one-time deploy backfill that seeded the library. How an item's envelope is recorded and later changed belongs to `envelope-attribution`. Occasions belong to `occasions-and-trips`. Receipt and item budget choices belong to `envelope-attribution` and `occasions-and-trips`. Trash and purge belong to `trash`. YNAB connection and budget selection belong to `ynab-connection`.

## Requirements

### Requirement: Any signed-in caller manages the library
Every endpoint in this spec SHALL accept any authenticated caller, with either a JWT or an API key, in the User or Admin role. An unauthenticated request SHALL receive 401. The Envelopes page SHALL be open to every signed-in user and SHALL appear in the sidebar's Library group as "Envelopes".

#### Scenario: User role creates an envelope
- **WHEN** a caller with only the User role sends `POST /api/envelopes` with name "Groceries"
- **THEN** the server returns 201 and the envelope is created

#### Scenario: No credentials
- **WHEN** a request to `GET /api/envelopes` carries no token or API key
- **THEN** the server returns 401

### Requirement: Listing envelopes
`GET /api/envelopes` SHALL return 200 with `data`, a list of live envelopes, each with `id`, `name` and `isActive`. The list SHALL be ordered by name and SHALL include archived envelopes. The optional `isActive` query parameter SHALL narrow the list to active (`true`) or archived (`false`) envelopes. Deleted envelopes SHALL never appear.

#### Scenario: Archived envelopes are listed
- **WHEN** the library holds active "Groceries" and archived "Car"
- **THEN** `GET /api/envelopes` returns "Car" with `isActive` false, then "Groceries" with `isActive` true

#### Scenario: Only active envelopes
- **WHEN** a caller sends `GET /api/envelopes?isActive=true` to the same library
- **THEN** the response holds only "Groceries"

### Requirement: Reading one envelope
`GET /api/envelopes/{id}` SHALL return 200 with the envelope's `id`, `name` and `isActive`. An unknown or deleted id SHALL return a bodiless 404.

#### Scenario: Deleted envelope
- **WHEN** a caller reads an envelope that was deleted
- **THEN** the server returns 404 with no body

### Requirement: Creating an envelope
`POST /api/envelopes` SHALL take `name` and an optional `isActive` that defaults to true. The server SHALL trim leading and trailing whitespace from the name before it stores it. It SHALL return 201 with the new envelope and a `Location` of `/api/envelopes/{id}`.

#### Scenario: Name is trimmed
- **WHEN** a caller creates an envelope named "  Party  "
- **THEN** the server returns 201, the stored name is "Party", and `Location` is `/api/envelopes/<new id>`

#### Scenario: Created archived
- **WHEN** a caller creates "Old fund" with `isActive` false
- **THEN** the envelope is created archived and cannot be chosen for new purchases

### Requirement: Envelope name validation
On create and update, a name that is empty or only whitespace SHALL be rejected with 400 and a validation problem document. The 200-character limit SHALL apply to the name as sent, before trimming, so a longer name is rejected with 400 even when trimming would make it fit. Nothing SHALL be stored.

#### Scenario: Blank name
- **WHEN** a caller sends `POST /api/envelopes` with name "   "
- **THEN** the server returns 400 with the error "Name must not be blank." and no envelope is created

#### Scenario: Name too long
- **WHEN** a caller sends a name of 201 characters
- **THEN** the server returns 400 and no envelope is created

#### Scenario: Padding counts toward the limit
- **WHEN** a caller sends a 199-character name with two leading spaces
- **THEN** the server returns 400, though the trimmed name would fit

### Requirement: Envelope names are unique among live envelopes
No two live envelopes SHALL share the same trimmed name. The comparison SHALL be exact, so names that differ only in case are different. A create or rename that would repeat a live name SHALL return 409 with the `detail` "An envelope named '<name>' already exists." A deleted envelope's name SHALL be free for reuse. Saving an envelope under its own current name SHALL succeed.

#### Scenario: Duplicate on create
- **WHEN** "Groceries" exists and a caller creates "Groceries "
- **THEN** the server returns 409 with `detail` "An envelope named 'Groceries' already exists."

#### Scenario: Rename onto another envelope
- **WHEN** a caller renames "Food" to "Groceries" while "Groceries" exists
- **THEN** the server returns 409 with a `detail`, and "Food" keeps its name

#### Scenario: Name of a deleted envelope
- **WHEN** an unused envelope "Party" was deleted and a caller creates a new "Party"
- **THEN** the server returns 201

### Requirement: Renaming, archiving and restoring
`PUT /api/envelopes/{id}` SHALL take both `name` and `isActive` and SHALL replace both. It SHALL return 204. An unknown or deleted id SHALL return a bodiless 404. Setting `isActive` to false SHALL archive the envelope, and setting it to true SHALL restore it. Renaming or archiving SHALL NOT change any item's or receipt's recorded envelope, any item-type default, or any YNAB link.

#### Scenario: Archive keeps history
- **WHEN** a caller archives "Party", which 12 items and one item-type default use
- **THEN** the server returns 204, the 12 items still record "Party", and the default row still names "Party"

#### Scenario: Restore
- **WHEN** a caller sends `isActive` true for archived "Party"
- **THEN** "Party" can be chosen again

#### Scenario: Unknown id
- **WHEN** a caller sends `PUT /api/envelopes/{id}` for an id that does not exist
- **THEN** the server returns 404 with no body

### Requirement: An archived envelope cannot be newly chosen
An envelope that is archived, deleted or missing SHALL NOT be accepted as a new choice. Setting it as an item-type default SHALL return 400 with the `detail` "Envelope must exist and be active." A value already stored SHALL stay where it is.

#### Scenario: Archived envelope as a default
- **WHEN** a caller sets archived "Car" as the default for "Auto"
- **THEN** the server returns 400 with `detail` "Envelope must exist and be active." and no default changes

### Requirement: Only an unused envelope can be deleted
`DELETE /api/envelopes/{id}` SHALL refuse with 409 while any receipt item, any receipt's paid-from choice, or any item-type default uses the envelope. Items and receipts in the trash SHALL count as uses. The `detail` SHALL give each count and say to archive the envelope instead. The extensions `itemCount`, `receiptCount` and `defaultCount` SHALL carry the counts. An unknown or deleted id SHALL return a bodiless 404.

#### Scenario: Envelope in use
- **WHEN** a caller deletes "Food", which 1 live item, 1 trashed item, 1 receipt's paid-from and 1 default use
- **THEN** the server returns 409 with `detail` "Cannot delete — the envelope is used by 2 item(s), 1 receipt(s) and 1 item-type default(s). Archive it instead."
- **AND** the body has `itemCount` 2, `receiptCount` 1 and `defaultCount` 1, and "Food" still exists

#### Scenario: Unknown id
- **WHEN** a caller deletes an id that does not exist
- **THEN** the server returns 404 with no body

### Requirement: Deleting an unused envelope
Deleting an unused envelope SHALL return 204 and soft-delete it as `trash` describes. The envelope SHALL then disappear from every envelope read. Its YNAB links in every budget SHALL be removed in the same write.

#### Scenario: Linked but unused envelope
- **WHEN** a caller deletes unused "Retired", which has a YNAB link in budget A
- **THEN** the server returns 204, `GET /api/envelopes/{id}` returns 404, and budget A has no link for it

### Requirement: Item-type default list
`GET /api/item-type-envelope-defaults` SHALL return 200 with `data`, one row per item type that has a default. Each row SHALL have `categoryId` (the taxonomy category identity), `envelopeId` and `updatedAt`. Rows whose envelope is archived SHALL still be listed.

#### Scenario: Archived envelope's default is listed
- **WHEN** the default for "Auto" names "Car" and "Car" is later archived
- **THEN** the list still returns the "Auto" row with "Car"'s id

### Requirement: Setting an item-type default
`PUT /api/item-type-envelope-defaults/{categoryId}` with `envelopeId` SHALL create the item type's default, or replace it if one exists. Each item type SHALL have at most one default. The server SHALL return 200 with `categoryId`, `envelopeId` and `updatedAt`.

#### Scenario: Replace a default
- **WHEN** "Grocery" defaults to "Groceries" and a caller sets it to "Food"
- **THEN** the server returns 200 with envelope "Food", and the list holds one row for "Grocery"

### Requirement: Item-type default validation
Setting a default SHALL require an item type that exists and is unarchived in the current taxonomy revision. Otherwise the server SHALL return 400 with the `detail` "Item type must be selectable in the current taxonomy." The envelope SHALL exist and be active, as required above. When two first-time sets for one item type race, the loser SHALL receive 409 with the `detail` "A default for this item type was set concurrently. Refresh and retry."

#### Scenario: Archived item type
- **WHEN** a caller sets a default for an item type that is archived in the current taxonomy
- **THEN** the server returns 400 with `detail` "Item type must be selectable in the current taxonomy."

#### Scenario: Unknown item type
- **WHEN** a caller sets a default for a category id that is not in the current taxonomy revision
- **THEN** the server returns 400 with the same `detail`

### Requirement: Removing an item-type default
`DELETE /api/item-type-envelope-defaults/{categoryId}` SHALL remove the item type's default and return 204. When the item type has no default, it SHALL return a bodiless 404. It SHALL NOT check whether the item type is still selectable.

#### Scenario: No default to remove
- **WHEN** a caller removes the default for an item type that has none
- **THEN** the server returns 404 with no body

### Requirement: Defaults are inherited by child item types
An item type's effective default SHALL be the default of the nearest item type on its path, itself first, then each ancestor in turn, whose envelope is active. Defaults whose envelope is archived SHALL be skipped. When nothing on the path has a usable default, the item type SHALL have no default. When an item takes this default, and that changing a default never moves a recorded envelope, are defined in `envelope-attribution`.

#### Scenario: Child inherits
- **WHEN** "Grocery" defaults to "Groceries" and "Grocery > Meat" has no default of its own
- **THEN** the effective default of "Grocery > Meat" is "Groceries"

#### Scenario: Own default wins
- **WHEN** "Grocery" defaults to "Groceries" and "Grocery > Meat" defaults to "Party"
- **THEN** the effective default of "Grocery > Meat" is "Party"

#### Scenario: Archived default falls back
- **WHEN** "Grocery > Meat" defaults to archived "Party" and "Grocery" defaults to "Groceries"
- **THEN** the effective default of "Grocery > Meat" is "Groceries"

### Requirement: YNAB links belong to the selected budget
`GET /api/ynab/envelope-mappings` SHALL return 200 with `data`, the envelope links of the selected YNAB budget, ordered by envelope name. Each link SHALL have `id`, `envelopeId`, `envelopeName`, `ynabCategoryId`, `ynabCategoryName`, `ynabCategoryGroupName`, `ynabBudgetId`, `createdAt` and `updatedAt`. Links of other budgets SHALL NOT appear. With no budget selected, `data` SHALL be empty. Each envelope SHALL have at most one link per budget, and many envelopes MAY link to the same YNAB category.

#### Scenario: Two budgets
- **WHEN** "Food" links to a category in budget A and "Car" links to one in budget B, and budget A is selected
- **THEN** the list holds only the "Food" link

#### Scenario: No budget selected
- **WHEN** no YNAB budget is selected
- **THEN** the server returns 200 with an empty `data`

### Requirement: Linking an envelope to a YNAB category
`PUT /api/ynab/envelope-mappings/{envelopeId}` SHALL take `ynabBudgetId`, `ynabCategoryId`, `ynabCategoryName` and `ynabCategoryGroupName`. It SHALL create the envelope's link in that budget, or replace the existing one, and return 200 with the link. An archived envelope MAY be linked. A successful write SHALL broadcast a `ynab-mapping` change: `created` for a new link and `updated` for a replaced one (see `realtime-updates`).

#### Scenario: Replace a link
- **WHEN** "Food" links to "Everyday: Groceries" in the selected budget and a caller links it to "Everyday: Dining"
- **THEN** the server returns 200, "Food" has one link in that budget, and it names "Dining"

### Requirement: YNAB link validation
A link's `ynabBudgetId` SHALL match the selected budget after both are put in canonical GUID form. Otherwise, or when no budget is selected, the server SHALL return 400 with the `detail` "The mapping budget must match the selected YNAB budget." A blank `ynabCategoryId` SHALL return 400. An unknown or deleted envelope SHALL return 404 with the `detail` "Envelope <id> not found".

#### Scenario: Another budget
- **WHEN** a caller sends a `ynabBudgetId` that is not the selected budget
- **THEN** the server returns 400 with `detail` "The mapping budget must match the selected YNAB budget." and nothing is written

#### Scenario: Unknown envelope
- **WHEN** a caller links an envelope id that does not exist
- **THEN** the server returns 404 with `detail` "Envelope <id> not found"

### Requirement: Unlinking an envelope
`DELETE /api/ynab/envelope-mappings/{envelopeId}` SHALL remove the envelope's link in the selected budget only and return 204. It SHALL broadcast a `ynab-mapping` `deleted` change. When the envelope has no link in the selected budget, or no budget is selected, it SHALL return a bodiless 404.

#### Scenario: Other budget's link survives
- **WHEN** "Food" has links in budgets A and B, budget A is selected, and a caller unlinks "Food"
- **THEN** the server returns 204, and the budget B link remains

#### Scenario: Nothing to unlink
- **WHEN** a caller unlinks an envelope that has no link in the selected budget
- **THEN** the server returns 404 with no body

### Requirement: Listing envelopes without a YNAB link
`GET /api/ynab/envelope-mappings/unmapped` SHALL return 200 with `data`, the envelopes that have no link in the selected budget, ordered by name. It SHALL include every live active envelope and every envelope that a receipt item records, including archived ones. It SHALL leave out archived envelopes that no item records. With no budget selected, `data` SHALL be empty.

#### Scenario: Archived but in use
- **WHEN** active "Car" and archived "Retired" have no link in budget A, "Retired" is recorded on an item, archived "Unused" is recorded on none, and "Food" is linked in budget A
- **THEN** with budget A selected, the list is "Car", then "Retired"

### Requirement: Library changes are audited
Creating, renaming, archiving and deleting an envelope, setting and removing an item-type default, and setting and removing a YNAB link SHALL each be recorded in the change audit log with the acting user or API key (see `change-audit-log`).

#### Scenario: Archive is audited
- **WHEN** a user archives "Party"
- **THEN** the change audit log holds an update to that envelope with `isActive` changing from true to false

### Requirement: One-time envelope backfill at deploy
After the database migrations run, the deploy SHALL run the envelope backfill once per database. It SHALL run only when no backfill marker exists and the database has items with source `historical` or legacy node-keyed YNAB category mappings. A fresh database SHALL be left untouched. A finished backfill SHALL write a marker, so it never runs again.

#### Scenario: Fresh install
- **WHEN** a new database with no purchases and no legacy mappings is deployed
- **THEN** no envelopes, defaults or marker are created

#### Scenario: Second deploy
- **WHEN** the backfill marker exists and the app is deployed again
- **THEN** the backfill does not run

### Requirement: What the backfill creates
The backfill SHALL create one active envelope for each distinct set of YNAB categories that items or mapped item types resolved to, linked to those categories. It SHALL name it after the selected budget's category, or the category id when the name is blank. Each root whose items resolved to nothing SHALL get an archived, unlinked envelope named after it. Mapped item types SHALL get defaults. Repeated names SHALL get " (2)", " (3)" suffixes.

#### Scenario: Two roots share a YNAB category
- **WHEN** items under "Grocery" and "Household" both pushed to the YNAB category "Groceries"
- **THEN** the backfill creates one active envelope "Groceries", linked to that category, and both items record it

#### Scenario: Unmapped root
- **WHEN** classified items under root "Pets" resolved to no YNAB category
- **THEN** the backfill creates an archived envelope "Pets" with no YNAB link, and those items record it

#### Scenario: Legacy mapping with no category
- **WHEN** a legacy mapping row names the YNAB category "Gifts" but has no Receipts category, and no other envelope links to "Gifts"
- **THEN** the backfill creates an active envelope "Gifts" linked to that category, used by no item

### Requirement: Envelopes page library section
The Envelopes page SHALL show an "Envelopes" card listing every live envelope by name. An archived envelope SHALL carry an "Archived" badge. While the YNAB links have loaded, each row SHALL show "YNAB: <group>: <category>" for its link in the selected budget, or "Not linked to YNAB". While links load or fail, no YNAB line SHALL show. The card SHALL show "Loading…" while loading, "The envelope list is unavailable." on a read failure, and "No envelopes yet." when empty.

#### Scenario: Linked and unlinked rows
- **WHEN** "Groceries" links to "Everyday: Groceries" and "Travel" has no link
- **THEN** the rows read "YNAB: Everyday: Groceries" and "Not linked to YNAB"

#### Scenario: Read failure
- **WHEN** `GET /api/envelopes` fails
- **THEN** the card shows "The envelope list is unavailable."

### Requirement: Adding and renaming on the Envelopes page
The "Add" button SHALL create an active envelope with the trimmed name. The client SHALL reject an empty name ("Name is required") or one over 200 characters ("Name must be 200 characters or fewer") without calling the server. On success the field SHALL clear and "Envelope created" SHALL show. "Rename" SHALL open an inline form with "Save" and "Cancel" that keeps the archive state. On a refusal the input SHALL stay and an error toast SHALL show the `detail`.

#### Scenario: Duplicate name kept
- **WHEN** the user adds "Groceries" while it exists
- **THEN** an error toast shows the 409 detail and the field still holds "Groceries"

#### Scenario: Blank name
- **WHEN** the user presses "Add" with an empty field
- **THEN** "Name is required" shows and no request is sent

### Requirement: Archiving and deleting on the Envelopes page
Each row SHALL offer "Archive" on an active envelope and "Restore" on an archived one, which toggle `isActive`. "Delete" SHALL ask "Delete envelope?" and SHALL delete only after the user confirms. Cancelling SHALL delete nothing. A server refusal SHALL show as an error toast with the problem's `detail`. Every envelope action SHALL be disabled while an envelope write is pending.

#### Scenario: Delete refused
- **WHEN** the user confirms deleting "Food", which purchases use
- **THEN** an error toast shows the server's "Cannot delete — the envelope is used by …" detail, and "Food" stays listed

#### Scenario: Delete cancelled
- **WHEN** the user presses "Delete" on "Travel" and then "Cancel"
- **THEN** no request is sent and "Travel" stays listed

### Requirement: Item-type defaults list on the Envelopes page
The Envelopes page SHALL show an "Item type defaults" card that lists each default as the item type's full path and the envelope's name, sorted by path. A default whose item type is not selectable SHALL read "Archived or unknown item type". "Remove" on a row SHALL delete that default. With no defaults the card SHALL read "No defaults yet. Purchases without a default need an envelope before they can be pushed to YNAB." A read failure SHALL show "Item type defaults are unavailable."

#### Scenario: Empty
- **WHEN** no item type has a default
- **THEN** the card reads "No defaults yet. Purchases without a default need an envelope before they can be pushed to YNAB."

### Requirement: Adding a default on the Envelopes page
The user SHALL add or replace a default by picking an item type and an envelope and pressing "Save default". The item type picker SHALL offer only selectable item types and no "Unclassified" choice. The envelope picker SHALL offer only active envelopes. "Save default" SHALL be enabled only when both are chosen.

#### Scenario: Only active envelopes offered
- **WHEN** "Groceries" is active and "Car" is archived
- **THEN** the envelope picker lists "Groceries" and not "Car"

#### Scenario: Save needs both choices
- **WHEN** the user has picked an item type but no envelope
- **THEN** "Save default" is disabled

### Requirement: Envelope Mapping card rows
The YNAB settings page SHALL show an "Envelope Mapping" card that lists every active envelope, plus each archived envelope that still has a link, with an "Archived" badge. With no budget selected it SHALL read "Select a budget above to link envelopes." With no rows it SHALL read "No active envelopes found. Create an envelope first." A read failure SHALL show "YNAB envelope links are unavailable. Any links shown are last known." with a retry.

#### Scenario: Archived envelope stays while linked
- **WHEN** archived "Retired" is linked and archived "Unused" is not
- **THEN** the card lists "Retired" with an "Archived" badge and does not list "Unused"

### Requirement: Linking from the Envelope Mapping card
Each row SHALL have a YNAB category picker grouped by YNAB category group, showing "Not linked" when unlinked. Choosing a different category SHALL link the envelope and show "Envelope linked to YNAB". Choosing the category already linked SHALL send nothing. "Remove" SHALL appear only on linked rows and SHALL unlink with "Envelope unlinked from YNAB". Pickers and buttons SHALL be disabled while reads are unavailable or a link write is pending.

#### Scenario: Link an envelope
- **WHEN** the user picks "Dining" in the "Everyday" group for "Food"
- **THEN** the client sends `PUT /api/ynab/envelope-mappings/{Food id}` with the selected budget's id, and "Envelope linked to YNAB" shows

#### Scenario: Unlink
- **WHEN** the user presses "Remove" on linked "Food"
- **THEN** the client sends `DELETE /api/ynab/envelope-mappings/{Food id}`, and "Envelope unlinked from YNAB" shows
