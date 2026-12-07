## RENAMED Requirements

- FROM: `### Requirement: Any signed-in caller may use the connection endpoints`
- TO: `### Requirement: Who may use the connection endpoints`

## MODIFIED Requirements

### Requirement: Who may use the connection endpoints
Every endpoint in this capability SHALL require an authenticated caller, by JWT or by API key, and an unauthenticated request SHALL return 401. Selecting the budget and deleting previous-budget mappings SHALL also require the `Admin` role; a signed-in caller without it SHALL receive 403 with no body. Every other endpoint here SHALL allow any role, including `User`.

#### Scenario: Non-admin selects a budget
- **WHEN** a signed-in user with only the `User` role sends `PUT /api/ynab/settings/budget` with a valid budget ID
- **THEN** the server returns 403 with no body and the selection does not change

#### Scenario: Non-admin API key deletes previous-budget mappings
- **WHEN** an API key whose user has only the `User` role sends `DELETE /api/ynab/stale-mappings`
- **THEN** the server returns 403 with no body and no mapping is deleted

#### Scenario: Non-admin reads mappings
- **WHEN** a signed-in user with only the `User` role sends `GET /api/ynab/account-mappings`
- **THEN** the server returns 200

#### Scenario: Anonymous caller
- **WHEN** a request to `GET /api/ynab/account-mappings` carries no credentials
- **THEN** the server returns 401

### Requirement: YNAB settings page, connection and budget
The `/settings/ynab` page ("YNAB") SHALL be open to any signed-in user. Its Connection Status card SHALL show Connected, Disconnected or Not Configured. Without a token, the budget and mapping cards SHALL be hidden. The Budget Selection card SHALL list the token's budgets by name and save a choice at once. Its selector SHALL be disabled while budgets or the selection are loading, failing or saving, and always for a user without the `Admin` role.

#### Scenario: Token rejected
- **WHEN** a user opens `/settings/ynab` and the connection status reports configured but not connected
- **THEN** the card shows Disconnected and "YNAB PAT is configured but the connection failed. Check your token."

#### Scenario: Not configured
- **WHEN** a user opens `/settings/ynab` without a token set
- **THEN** the card shows Not Configured with a hint to set `YNAB_PAT`, and no budget or mapping cards appear

#### Scenario: Choosing a budget
- **WHEN** an Admin picks "Household" from the budget selector
- **THEN** the selection is saved and a "YNAB budget selected" toast appears

#### Scenario: Non-admin
- **WHEN** a user without the `Admin` role opens `/settings/ynab` with a budget selected
- **THEN** the selector shows the selected budget and is disabled, with the note "Only an Admin can choose the budget."

### Requirement: YNAB settings page, previous-budget banner
When the selected budget has previous-budget mappings, the settings page SHALL show a banner naming the counts ("N account mapping(s)" and "M envelope link(s)") and saying they are preserved and ignored. For an Admin it SHALL offer "Delete previous-budget mappings"; pressing it SHALL call `DELETE /api/ynab/stale-mappings` and confirm with "Cleared <total> stale mapping(s)". The button SHALL be disabled while the budget is unverified, the counts are loading or a clear is running.

#### Scenario: Clear after a switch
- **WHEN** the banner reports 2 account mappings and 3 envelope links and an Admin presses "Delete previous-budget mappings"
- **THEN** the rows are deleted and "Cleared 5 stale mapping(s)" appears

## ADDED Requirements

### Requirement: Previous-budget banner for non-admins
For a user without the `Admin` role, the previous-budget banner SHALL show the counts and say "An Admin can delete them." instead of offering the delete button.

#### Scenario: Non-admin with previous-budget mappings
- **WHEN** a `User` opens `/settings/ynab` and the selected budget has 1 previous-budget account mapping
- **THEN** the banner shows "1 account mapping(s)" and "An Admin can delete them.", and no delete button
