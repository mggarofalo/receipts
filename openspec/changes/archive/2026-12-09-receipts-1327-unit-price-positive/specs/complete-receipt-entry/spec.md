## MODIFIED Requirements

### Requirement: Adding line items
The Line Items section SHALL add an item from an optional item code, a required description (trimmed), a quantity above 0 (default 1), a unit price above 0 with up to four decimals, and an optional category. Add Item SHALL append the line, reset the draft and focus Item Code. Each row SHALL show description, quantity, unit price, line total, category path ("Unclassified" for an empty choice) and envelope chip. The header SHALL show the subtotal.

#### Scenario: Four-decimal price
- **WHEN** the user adds quantity 3 at unit price 0.3333
- **THEN** the row keeps unit price 0.3333 and shows line total $1.00

#### Scenario: Free line refused at submit
- **WHEN** the user enters a line at unit price 0 and clicks Add Item
- **THEN** the field shows "Unit price must be positive." and no row is added, so no save can fail on it

#### Scenario: Whitespace description
- **WHEN** the user enters "   " as the description and clicks Add Item
- **THEN** the field shows "Description is required" and no row is added

### Requirement: Editing and removing line items
Each line SHALL offer Edit and Remove. Edit SHALL let the user change description, quantity, unit price and category in place. Enter or the check button SHALL save the change, and the cross button SHALL cancel it. A change with an empty description or a unit price of 0 SHALL NOT save.

#### Scenario: Edit quantity
- **WHEN** the user edits a line from quantity 1 to 2 and presses Enter
- **THEN** the line shows quantity 2 and its line total doubles

#### Scenario: Empty edit
- **WHEN** the user clears the description in edit mode and clicks the check button
- **THEN** the line stays in edit mode and keeps its saved values

## ADDED Requirements

### Requirement: Item unit price matches the server
The New Receipt line items and the receipt detail Add Item form SHALL refuse a unit price of 0 or less with "Unit price must be positive.", the server's message.

#### Scenario: Zero on the detail page
- **WHEN** the user enters unit price 0 in the receipt detail Add Item form and submits
- **THEN** the field shows "Unit price must be positive." and no request is sent
