## MODIFIED Requirements

### Requirement: Change Password page
The client SHALL show a Change Password page at `/change-password` with Current password, New password and Confirm new password fields, for any signed-in user. It SHALL require a current password, a new password of at least 8 characters that differs from it, and a matching confirmation. It SHALL show the server's `error_description` on failure. On success it SHALL go to `/` and show "Password changed.". It SHALL redirect to `/login` when no one is signed in.

#### Scenario: Mismatched confirmation
- **WHEN** the new password and the confirmation differ
- **THEN** the page shows "Passwords do not match" and sends no request

#### Scenario: Server rejects the change
- **WHEN** the server returns 400 with `error_description` "Incorrect password."
- **THEN** the page shows "Incorrect password."

#### Scenario: Opened without a required reset
- **WHEN** a signed-in user who does not need a reset chooses Change password from the user menu
- **THEN** the page shows the form with the subtitle "Choose a new password" and a "Cancel" link to `/`

#### Scenario: Required reset
- **WHEN** a signed-in user whose session requires a reset opens the page
- **THEN** the page shows the subtitle "Required before continuing" and no "Cancel" link

#### Scenario: Successful change
- **WHEN** the server accepts the change
- **THEN** the client goes to `/` and shows "Password changed."
