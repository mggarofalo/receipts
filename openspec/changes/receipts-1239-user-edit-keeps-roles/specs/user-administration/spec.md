## MODIFIED Requirements

### Requirement: Edit a user
`PUT /api/users/{userId}` SHALL update the user's `email`, `firstName`, `lastName` and disabled state in one change. The body SHALL carry `email`, `isDisabled`, optional names and an optional `role`. The user name SHALL follow the email. Success SHALL return 204. An unknown user SHALL return 404 with no body. A body that fails validation, or a new email that another account uses, SHALL return 400 and change nothing.

#### Scenario: Promote and rename
- **WHEN** an Admin sends `PUT /api/users/{id}` with email "jo@example.com", role "Admin" and `isDisabled` false for a user who holds only "User"
- **THEN** the server returns 204, the email and user name become "jo@example.com", and the roles become ["Admin"]

#### Scenario: A user with two roles
- **WHEN** a user holds both "Admin" and "User" and an Admin edits them with role "User"
- **THEN** the user's roles become ["User"]

#### Scenario: Duplicate email on edit
- **WHEN** an Admin changes a user's email to one another account uses
- **THEN** the server returns 400 with a `detail`, and the user's profile and roles are unchanged

### Requirement: Users page dialogs
New user SHALL open a dialog for first name, last name, email, password and role, with "User" preselected. It SHALL say the new user must change their password on first sign-in. Edit SHALL open a dialog for names, email, a checkbox per role and an "Account Disabled" checkbox. Reset PW SHALL ask for a new password of at least 8 characters.

#### Scenario: Create from the page
- **WHEN** an Admin fills in the New user dialog and submits it
- **THEN** the client posts to `/api/users`, closes the dialog, shows "User created" and refreshes the list

#### Scenario: Edit prefills
- **WHEN** an Admin clicks Edit on a disabled user who holds "User"
- **THEN** the dialog opens with "User" checked, "Admin" unchecked and "Account Disabled" checked

## ADDED Requirements

### Requirement: Editing a user leaves roles alone unless a role is sent
Without `role`, `PUT /api/users/{userId}` SHALL leave the user's roles unchanged. With `role`, the roles SHALL become exactly that one role, which drops any other role the user held.

#### Scenario: Edit without a role
- **WHEN** a user holds both "Admin" and "User" and an Admin sends `PUT` with a new first name and no `role`
- **THEN** the server returns 204, the first name changes, and the user still holds "Admin" and "User"

### Requirement: Edit dialog changes roles one at a time
The Edit dialog SHALL prefill a checkbox for every role the user holds and SHALL require at least one. Saving SHALL send `PUT` without `role`, read the user's current roles, then add each checked role they lack and remove each role they hold that is unchecked, through the role routes, adding before removing.

#### Scenario: Name-only edit keeps both roles
- **WHEN** an Admin changes only the last name of a user who holds "Admin" and "User" and saves
- **THEN** the client sends `PUT` without `role` and no role requests, and the user keeps both roles

#### Scenario: Remove one role
- **WHEN** an Admin unchecks "Admin" for a user who holds "Admin" and "User" and saves
- **THEN** the client sends `PUT` without `role`, then `DELETE /api/users/{id}/roles/Admin`
