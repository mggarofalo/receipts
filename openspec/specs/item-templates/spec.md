# item-templates Specification

## Purpose

Defines item templates: named products with an optional default price, item code and description that help a person enter receipt items. It covers the `/api/item-templates` routes (read, list, create, update, delete, deleted list, restore, similar-item search and history candidates) and how a template fills in an item during entry. The web client has no template management page. Trash rules and the Recycle Bin belong to `trash`, the entry pages to `complete-receipt-entry` and `receipt-records`, and canonical product entries to `normalized-descriptions`.

## Requirements

### Requirement: Template shape
A template SHALL have an `id`, a non-empty `name`, and optional `description`, `defaultCategory`, `defaultSubcategory`, `defaultUnitPrice` (with `defaultUnitPriceCurrency`) and `defaultItemCode`. The `defaultCategory` and `defaultSubcategory` texts SHALL be stored labels only. They SHALL NOT set an item's type (see `purchase-classification`).

#### Scenario: Labels do not classify
- **WHEN** a template has `defaultCategory` "Groceries" and a person enters an item from it
- **THEN** the item gets no item type from that label

### Requirement: Template access
Every `/api/item-templates` route SHALL accept any authenticated caller, with a bearer token or an API key, in role Admin or User. An unauthenticated request SHALL return 401.

#### Scenario: Ordinary user reads templates
- **WHEN** a user with role User calls `GET /api/item-templates`
- **THEN** the server returns 200 with a page of templates

#### Scenario: Not signed in
- **WHEN** a request to `GET /api/item-templates` has no credentials
- **THEN** the server returns 401

### Requirement: Read one template
`GET /api/item-templates/{id}` SHALL return 200 with the template. It SHALL return a bodiless 404 when no live template has that ID, including a template in the trash.

#### Scenario: Trashed template
- **WHEN** template T has been deleted and a user requests `GET /api/item-templates/T`
- **THEN** the server returns 404 with no body

### Requirement: List and search templates
`GET /api/item-templates` SHALL return `data`, `total`, `offset` and `limit` for live templates, ordered by name unless sorted otherwise. `offset` SHALL default to 0 and `limit` to 50. `q` SHALL keep templates whose name contains the trimmed text, ignoring case, and `total` SHALL count those matches. A blank `q` SHALL mean no filter.

#### Scenario: Search by part of a name
- **WHEN** templates "Gallon of Milk", "Oat Milk" and "Loaf of Bread" exist and a user requests `q=MILK`
- **THEN** the response lists the two milk templates and `total` is 2

#### Scenario: Blank search
- **WHEN** a user requests `q=%20%20`
- **THEN** the response lists every live template

### Requirement: Template paging rules
The template list and the deleted-template list SHALL accept `sortBy` `name` only and `sortDirection` `asc` or `desc`. They SHALL return 400 with `detail` "offset must be >= 0", "limit must be between 1 and 500", "Invalid sortBy '<value>'. Allowed: name" or "Invalid sortDirection '<value>'. Allowed: asc, desc".

#### Scenario: Limit too large
- **WHEN** a user requests `limit=501`
- **THEN** the server returns 400 with `detail` "limit must be between 1 and 500"

#### Scenario: Unknown sort column
- **WHEN** a user requests `sortBy=price`
- **THEN** the server returns 400 with `detail` "Invalid sortBy 'price'. Allowed: name"

### Requirement: Create a template
`POST /api/item-templates` SHALL create a template and return 200 with it. The name SHALL NOT be empty ("Name must not be empty."). A `defaultUnitPrice`, when given, SHALL be above 0 ("Default unit price must be positive.") and below 100,000,000,000,000. A failure SHALL return 400 with a validation problem document. A create SHALL publish one "created" change (see `realtime-updates`).

#### Scenario: Valid template
- **WHEN** a user posts name "Gallon of Milk", default unit price 4.99 and default item code "MILK-GAL"
- **THEN** the server returns 200 with a new `id` and those values

#### Scenario: Zero default price
- **WHEN** a user posts name "Free Sample" with default unit price 0
- **THEN** the server returns 400 with "Default unit price must be positive."

#### Scenario: Price too large
- **WHEN** a user posts default unit price 100000000000000
- **THEN** the server returns 400 with "Default unit price must be less than 100,000,000,000,000."

### Requirement: Live template names are unique
At most one live template SHALL have a given name. Creating or renaming a template to the name of another live template SHALL fail with 500 and SHALL NOT store a second template with that name. Restore is the only route that answers this case with 409 (see `trash`). A trashed template's name SHALL be free for reuse.

#### Scenario: Name reuse after delete
- **WHEN** template "Bananas" is deleted and a user creates a new "Bananas"
- **THEN** the new template is created

#### Scenario: Duplicate live name
- **WHEN** a live template "Bananas" exists and a user posts another "Bananas"
- **THEN** the server returns 500 and only one live "Bananas" exists

### Requirement: Saving a template declares its product
Creating or updating a template SHALL link it to the Active normalized description whose canonical name equals the template's trimmed name, ignoring case. It SHALL create that entry when none exists and SHALL reinstate a rejected entry of that name (see `normalized-descriptions`). If linking fails, the template SHALL still be saved, unlinked.

#### Scenario: New product name
- **WHEN** a user creates template "Oat Milk" and no normalized description of that name exists
- **THEN** an Active normalized description "Oat Milk" exists and the template is linked to it

#### Scenario: Matching service down
- **WHEN** the link step fails while a user creates template "Oat Milk"
- **THEN** the server still returns 200 and the template is stored without a link

### Requirement: Update a template
`PUT /api/item-templates/{id}` SHALL replace the template's fields and return 204. The route ID SHALL win over any ID in the body. The body SHALL pass the create rules, and its `id` SHALL NOT be the empty GUID ("ID must not be empty."). A missing or trashed template SHALL return a bodiless 404. An update SHALL publish one "updated" change.

#### Scenario: Missing template
- **WHEN** a user updates an ID that does not exist
- **THEN** the server returns 404 with no body

#### Scenario: Body ID ignored
- **WHEN** a user sends `PUT /api/item-templates/A` with body `id` B
- **THEN** template A is updated and B is unchanged

### Requirement: Concurrent template updates
An update SHALL return 409 with a `detail` asking the caller to reload, such as "An item template changed while it was being updated. Reload it and try again.", when another write changed or deleted the template while the update ran. The refused update SHALL change nothing and publish nothing.

#### Scenario: Concurrent change
- **WHEN** two users update template T at the same moment and the other update commits first
- **THEN** this update returns 409 with a reload `detail` and changes nothing

### Requirement: Delete templates
`DELETE /api/item-templates` SHALL take a JSON array of template IDs, move each live one to the trash (see `trash`), and return 204. IDs that match no live template SHALL be skipped and the server SHALL still return 204. A delete SHALL publish one "deleted" change listing every requested ID. A deleted template SHALL leave reads, lists, similar-item search and history-candidate checks.

#### Scenario: Delete two
- **WHEN** a user deletes templates A and B
- **THEN** the server returns 204, and neither appears in `GET /api/item-templates`

#### Scenario: Unknown ID
- **WHEN** a user deletes an ID that matches no template
- **THEN** the server returns 204 and nothing changes

### Requirement: Trashed templates
`GET /api/item-templates/deleted` SHALL page through trashed templates with the template paging rules. `POST /api/item-templates/{id}/restore` SHALL restore a trashed template and return 204, and SHALL publish one "updated" change. It SHALL return a bodiless 404 when the ID is not a trashed template, and 409 when a live template already has the name (see `trash`).

#### Scenario: Restore a live template
- **WHEN** a user restores a template that is not in the trash
- **THEN** the server returns 404 with no body

#### Scenario: Deleted list
- **WHEN** templates A and B are in the trash and a user requests `GET /api/item-templates/deleted`
- **THEN** the response lists A and B with `total` 2

### Requirement: Similar-item search
`GET /api/item-templates/similar` SHALL take `q`, `limit` (default 5), `threshold` (default 0.3) and `semantic` (default true). It SHALL search live template names and the descriptions of live items on live receipts. A row SHALL qualify when its trigram similarity to `q` reaches `threshold`. When `semantic` is true and embeddings work, a row SHALL also qualify when its embedding similarity reaches 0.80.

#### Scenario: Template and history
- **WHEN** template "Gallon of Milk" exists, an item "MILK 2% GAL" was bought, and a user searches `q=milk`
- **THEN** the response can include both rows, one with `source` `template` and one with `source` `history`

#### Scenario: Embeddings unavailable
- **WHEN** the embedding model fails while a user searches `q=milk`
- **THEN** the server still returns 200, ranked by trigram similarity alone

### Requirement: Similar-item scores and order
Each similar-item row SHALL report `name`, `similarity`, `semanticSimilarity` (null without a current embedding), `combinedScore`, `source` (`template` or `history`) and the row's default price and item code. `combinedScore` SHALL be 0.4 x trigram + 0.6 x semantic, or the trigram score alone without a semantic score. Rows SHALL be ordered by `combinedScore` descending, then name, and at most `limit` SHALL be returned.

#### Scenario: No embedding for a row
- **WHEN** a matching row has no current embedding and trigram similarity 0.5
- **THEN** its `semanticSimilarity` is null and its `combinedScore` is 0.5

### Requirement: Similar-item results are completions
Any row that meets the trigram threshold SHALL be returned only when it completes the typed text; a row that misses it needs semantic similarity of at least 0.80. Words are letter runs of two or more, without unit, packaging and filler words such as "oz" and "of". A row completes the text when it equals the text (trimmed, ignoring case), when two of its words start with typed words, or when one does and either side has one word. Fewer than `limit` rows MAY come back even when more rows match.

#### Scenario: Packaging-only match dropped
- **WHEN** a user searches `q=12 oz` and the only trigram match is "COFFEE 12 OZ"
- **THEN** that row is not returned, because "12 oz" has no product words

#### Scenario: Abbreviation reached by meaning
- **WHEN** a user searches `q=chicken br`, and "KS CHKN BRST" misses the trigram threshold but has embedding similarity 0.85
- **THEN** "KS CHKN BRST" is returned

### Requirement: History rows in similar-item search
A history row SHALL appear once per exact description, with the unit price and item code of its latest purchase and no default category. A history row whose description equals a matched template's name, ignoring case, SHALL be dropped in favour of the template.

#### Scenario: Template shadows history
- **WHEN** template "Gallon of Milk" and past items named "gallon of milk" both match
- **THEN** only the template row is returned for that name

#### Scenario: Latest price
- **WHEN** "Bananas" was bought at 0.25 in January and 0.29 in March
- **THEN** its history row has default unit price 0.29

### Requirement: History candidates
`GET /api/item-templates/history-candidates` SHALL list recurring item descriptions that have no template. It SHALL group live items on live receipts by description, ignoring case, and keep groups with at least `minCount` items (default 2). It SHALL drop a group whose description equals a live template's name, ignoring case. A `minCount` below 1 SHALL return 400 with `detail` "minCount must be >= 1". `offset` and `limit` SHALL follow the template paging rules.

#### Scenario: Already a template
- **WHEN** "Bananas" was bought 4 times and a live template named "BANANAS" exists
- **THEN** "Bananas" is not a candidate

#### Scenario: Bad minimum
- **WHEN** a user requests `minCount=0`
- **THEN** the server returns 400 with `detail` "minCount must be >= 1"

### Requirement: History candidate content
Each candidate SHALL report `name` and `suggestedUnitPrice` from its latest purchase, `occurrenceCount`, `lastPurchasedAt`, and `suggestedItemCode`, which is the most frequent non-empty code with ties broken alphabetically. Candidates SHALL be ordered by `occurrenceCount` descending, then name ascending, and the response SHALL carry the full `total`.

#### Scenario: Recurring description
- **WHEN** "Bananas" was bought 4 times with code "4011" three times and "4012" once
- **THEN** the candidate "Bananas" has `occurrenceCount` 4 and `suggestedItemCode` "4011"

### Requirement: Template prefill when adding an item
The Add Item form for a saved receipt SHALL load the first 50 templates by name. Typing at least two characters in Description SHALL fuzzy-match them on name, description and default item code and show up to 5 under "Item Templates", after any "Recent Descriptions". Choosing a template SHALL set the description to its name, and the unit price and item code to its defaults when they are set.

#### Scenario: Prefill from template
- **WHEN** the user types "milk" and chooses template "Gallon of Milk" with price 4.99 and code "MILK-GAL"
- **THEN** description is "Gallon of Milk", unit price is 4.99 and item code is "MILK-GAL"

#### Scenario: Templates fail to load
- **WHEN** the template request fails
- **THEN** the form shows "Template suggestions unavailable. You can enter the item manually." with a retry control

### Requirement: Template provenance on a new item
After a template is chosen, the client SHALL send its ID as `itemTemplateId` with `POST /api/receipts/{id}/receipt-items`. It SHALL drop the ID once the description no longer equals the template name, after trimming and ignoring case. When the template is live and linked to a normalized description that is not rejected, the server SHALL give the item that description with origin `template`. Otherwise it SHALL ignore the ID and still save the item.

#### Scenario: Edited after choosing
- **WHEN** the user chooses "Gallon of Milk" and then changes the description to "Orange Juice"
- **THEN** the create request carries no `itemTemplateId`

#### Scenario: Stale template ID
- **WHEN** an item is posted with the ID of a deleted template
- **THEN** the item is saved with no template-derived description

#### Scenario: Complete receipt ignores templates
- **WHEN** an item in `POST /api/receipts/complete` carries an `itemTemplateId`
- **THEN** the server ignores it

### Requirement: Templates in the web client
The client SHALL offer no page or control to create, edit or delete templates, and `/item-templates` SHALL redirect to `/receipts`. On the New Receipt page, templates SHALL appear only as "Template" rows in description suggestions, which fill the description alone (see `complete-receipt-entry`). Trashed templates SHALL appear in the Recycle Bin as "Item Template" (see `trash`).

#### Scenario: Old link
- **WHEN** a user opens `/item-templates`
- **THEN** the browser shows `/receipts`
