# Spec Delta

## MODIFIED Requirements

### Requirement: Default changes never move history
Changing or removing an item type's default envelope SHALL NOT change any item's recorded envelope. Any signed-in person may change a default (see `envelope-catalog`).

#### Scenario: Default changed
- **WHEN** a person changes the default for "Grocery" from "Groceries" to "Food"
- **THEN** items already recorded with "Groceries" keep it
