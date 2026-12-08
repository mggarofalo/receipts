# user-administration Specification

## Purpose

Defines how an Admin manages the people who can use the app: listing, creating, editing, disabling and re-enabling accounts, changing roles, and forcing a password reset, through `/api/users` and `/api/users/{userId}/roles` and the client's Users page at `/admin/users`. It also covers the rules that keep at least one enabled Admin and the effect a role or account change has on the target's open sessions. Signing in, tokens and the user's own password change belong to `authentication`; the Admin-route redirect and the navigation belong to `app-shell`; API key creation and use belong to `api-keys`; the security events these actions write are listed in `security-audit-log`.

## Requirements

### Requirement: Admin-only access
Every route under `/api/users` SHALL require the Admin role. A caller with no credentials SHALL receive 401. A signed-in caller without the Admin role SHALL receive 403 with no body. An API key whose owner holds the Admin role SHALL be accepted like that owner's JWT.

#### Scenario: Ordinary user lists users
- **WHEN** a caller with only the User role sends `GET /api/users`
- **THEN** the server returns 403 with no body

#### Scenario: Anonymous caller
- **WHEN** a caller with no token and no API key sends `GET /api/users`
- **THEN** the server returns 401

#### Scenario: Admin's API key
- **WHEN** a caller sends `GET /api/users` with an API key owned by an Admin
- **THEN** the server returns 200 with the user list

### Requirement: Two roles
The app SHALL know exactly two roles, `Admin` and `User`. Role names SHALL be matched case-sensitively. A request that names any other role SHALL be rejected with 400 and a `detail`, and nothing SHALL change.

#### Scenario: Wrong case
- **WHEN** an Admin sends `POST /api/users/{userId}/roles/admin`
- **THEN** the server returns 400 with `detail` "Valid roles: Admin, User"
- **AND** the user's roles are unchanged

#### Scenario: Unknown role on create
- **WHEN** an Admin creates a user with role "Owner"
- **THEN** the server returns 400 with the message "Role must be one of: Admin, User" and no user is created

### Requirement: List users
`GET /api/users` SHALL return one page of users with `data`, `total`, `offset` and `limit`. Each user SHALL carry `id`, `email`, `firstName`, `lastName`, `roles`, `isDisabled`, `createdAt` and `lastLoginAt`. `offset` SHALL default to 0 and `limit` to 50. `sortBy` SHALL accept `email`, `firstName`, `lastName` and `createdAt`, ignoring case. `sortDirection` SHALL accept `asc` or `desc`. Without `sortBy` the list SHALL be ordered by email.

#### Scenario: Default page
- **WHEN** an Admin sends `GET /api/users` and 3 users exist
- **THEN** the server returns 200 with 3 users ordered by email, `total` 3, `offset` 0 and `limit` 50

### Requirement: User list limits
`GET /api/users` SHALL return 400 with a `detail` for a negative offset, a limit outside 1 to 500, an unknown `sortBy` or an unknown `sortDirection`. A limit above 100 SHALL be served as 100, and the response `limit` SHALL say 100.

#### Scenario: Large limit is capped
- **WHEN** an Admin sends `GET /api/users?limit=200` and 150 users exist
- **THEN** the response holds 100 users, `limit` is 100 and `total` is 150

#### Scenario: Negative offset
- **WHEN** an Admin sends `GET /api/users?offset=-1`
- **THEN** the server returns 400 with `detail` "offset must be >= 0"

#### Scenario: Unsupported sort column
- **WHEN** an Admin sends `GET /api/users?sortBy=lastLoginAt`
- **THEN** the server returns 400 with a `detail` that lists the allowed columns

### Requirement: Get one user
`GET /api/users/{userId}` SHALL return the user's summary in the same shape as a list entry. An unknown id SHALL return 404 with no body. `isDisabled` SHALL be true only when an Admin disabled the account. A temporary lockout from failed sign-ins SHALL NOT make it true.

#### Scenario: Unknown user
- **WHEN** an Admin requests a user id that does not exist
- **THEN** the server returns 404 with no body

#### Scenario: Locked out but not disabled
- **WHEN** a user is locked out for 15 minutes after 5 failed sign-ins
- **THEN** `GET /api/users/{userId}` reports `isDisabled` false

### Requirement: Create a user
`POST /api/users` SHALL create an account from `email`, `password`, `role` and optional `firstName` and `lastName`. `email` SHALL be required and a valid address. `password` SHALL be required and at least 8 characters. `role` SHALL be `Admin` or `User`. The account's user name SHALL be its email. The new account SHALL have to change its password at first sign-in. Success SHALL return 200 with the new user's summary and SHALL record a `UserRegistered` security event.

#### Scenario: Create a user
- **WHEN** an Admin posts email "jane@example.com", password "Secure#Pass1" and role "User"
- **THEN** the server returns 200 with the user's `id`, `roles` ["User"], `isDisabled` false and `lastLoginAt` null
- **AND** Jane must change her password when she first signs in
- **AND** a `UserRegistered` event is recorded for Jane

### Requirement: Create rejects invalid accounts
A create request that fails validation SHALL return 400 with a validation problem document. A password or email that ASP.NET Identity rejects, such as a duplicate email or a password without a digit, SHALL return 400 with Identity's messages joined in `detail`. Neither SHALL create a user.

#### Scenario: Short password
- **WHEN** an Admin posts a password of 7 characters
- **THEN** the server returns 400 and no user is created

#### Scenario: Email already used
- **WHEN** an Admin posts an email that another account already uses
- **THEN** the server returns 400 with a `detail` that says the user name is already taken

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

### Requirement: Disable and re-enable an account
`DELETE /api/users/{userId}`, and `PUT` with `isDisabled` true, SHALL disable an account with the same effect. A disabled account SHALL be unable to sign in or use its API keys, and its data SHALL be kept. Disabling SHALL record an `AccountDisabled` security event. Re-enabling through `PUT` SHALL record `AccountEnabled` and SHALL lift only the Admin's disable, not a failed-sign-in lockout. Disabling an already disabled account SHALL return 204, change no credentials and record no event.

#### Scenario: Deactivate
- **WHEN** an Admin sends `DELETE /api/users/{id}` for an enabled user
- **THEN** the server returns 204, the user's `isDisabled` becomes true, and an `AccountDisabled` event is recorded

#### Scenario: Deactivate an unknown user
- **WHEN** an Admin sends `DELETE /api/users/{id}` for an id that does not exist
- **THEN** the server returns 404 with no body

#### Scenario: Disable twice
- **WHEN** an Admin disables a user who is already disabled
- **THEN** the server returns 204 and no new security event is recorded

#### Scenario: Re-enable
- **WHEN** an Admin sends `PUT /api/users/{id}` with `isDisabled` false for a disabled user
- **THEN** the server returns 204, the user can sign in again, and an `AccountEnabled` event is recorded

#### Scenario: Removing a role keeps the account disabled
- **WHEN** an Admin removes "Admin" from a disabled user who also holds "User"
- **THEN** the user's roles become ["User"] and the account stays disabled

### Requirement: Disabling or re-enabling ends every credential
Both disabling and re-enabling an account SHALL end every credential it held. Its refresh token SHALL be cleared. All its API keys SHALL be revoked, and re-enabling SHALL NOT bring them back. Its existing access tokens SHALL stop working on their next request. Its open realtime connections SHALL be closed after the change commits.

#### Scenario: Disable ends the session
- **WHEN** an Admin disables a user who is signed in and holds one active API key
- **THEN** the user's next request with their old access token returns 401
- **AND** their refresh token no longer renews the session
- **AND** their API key is revoked
- **AND** their open realtime connections are closed

#### Scenario: Re-enable does not revive old keys
- **WHEN** an Admin re-enables that user
- **THEN** the old API key stays revoked and the old refresh token still fails

### Requirement: Read and change roles one at a time
`GET /api/users/{userId}/roles` SHALL return `roles` for the user, or 404 with no body for an unknown user. `POST /api/users/{userId}/roles/{role}` SHALL add one role and `DELETE /api/users/{userId}/roles/{role}` SHALL remove one. Both SHALL return 204 on success and 404 with no body for an unknown user. Adding a role the user already has, or removing one they lack, SHALL succeed and change nothing.

#### Scenario: Add a role
- **WHEN** an Admin sends `POST /api/users/{id}/roles/Admin` for a user who holds only "User"
- **THEN** the server returns 204 and the user's roles are "Admin" and "User"

#### Scenario: No-op change
- **WHEN** an Admin sends `POST /api/users/{id}/roles/User` for a user who already holds "User"
- **THEN** the server returns 204 and the user's existing access token keeps working

### Requirement: A role change takes effect at once
When a change adds or removes a role, the user's existing access tokens SHALL stop working on their next request, and their open realtime connections SHALL be closed after the change commits. The user SHALL get the new roles in the next token they obtain. A change that leaves the role set and account state as they were, such as a profile-only edit, SHALL leave tokens and connections alone.

#### Scenario: Demotion
- **WHEN** an Admin removes "Admin" from another Admin who is signed in
- **THEN** that user's old access token returns 401 on its next request
- **AND** their open realtime connections are closed

#### Scenario: Promotion
- **WHEN** an Admin adds "Admin" to a user
- **THEN** the user's old access token returns 401, and a token issued afterwards carries the Admin role

#### Scenario: Profile-only edit
- **WHEN** an Admin changes only a user's first name
- **THEN** the user's existing access token keeps working and their connections stay open

### Requirement: Admins cannot remove their own authority
An Admin SHALL NOT disable their own account or remove their own Admin role, on any route. Such a request SHALL return 400 with a `detail` and change nothing, including profile fields sent in the same request. Because every change comes from an enabled Admin who cannot demote or disable themselves, at least one enabled Admin SHALL always remain.

#### Scenario: Self-demotion
- **WHEN** an Admin sends `DELETE /api/users/{ownId}/roles/Admin`
- **THEN** the server returns 400 with `detail` "Cannot remove your own Admin role."

#### Scenario: Self-demotion through edit
- **WHEN** an Admin sends `PUT /api/users/{ownId}` with role "User" and a new first name
- **THEN** the server returns 400, and neither the role nor the first name changes

#### Scenario: Self-disable
- **WHEN** an Admin sends `DELETE /api/users/{ownId}`
- **THEN** the server returns 400 with `detail` "Cannot disable your own account."

### Requirement: The acting Admin must be one enabled Admin
A change to roles or account state SHALL come from one signed-in Admin. When a request carries an `X-API-Key` header, only the key SHALL be used, and its owner SHALL be the acting user, even if a JWT is also sent. If the acting Admin was disabled or demoted before the change applies, the request SHALL return 409 with `detail` "You are no longer an enabled Admin." and change nothing.

#### Scenario: Two Admins demote each other at once
- **WHEN** Admin A removes Admin B's Admin role while Admin B removes Admin A's, at the same moment
- **THEN** exactly one change commits
- **AND** the other returns 409 with `detail` "You are no longer an enabled Admin."

#### Scenario: Disabled Admin acts
- **WHEN** an Admin whose account was just disabled tries to deactivate another user
- **THEN** the change is refused with 409 and the target is unchanged

#### Scenario: Admin JWT with an ordinary user's key
- **WHEN** a request carries an Admin's JWT and an API key owned by a user with only the "User" role
- **THEN** the server returns 403 with no body and nothing changes

#### Scenario: Admin JWT with their own key
- **WHEN** an Admin sends a role change with both their own JWT and their own API key
- **THEN** the change succeeds with 204

### Requirement: Changes are all or nothing
A profile, role and account-state change SHALL commit as one unit. If any step fails, none of its profile, role, credential or API key effects SHALL persist and no connection SHALL be closed. A concurrent edit to the same user SHALL return 409 with a `detail` that asks the caller to reload and retry.

#### Scenario: Concurrent edit
- **WHEN** another request saves the same user between this request's read and its write
- **THEN** the server returns 409 with a `detail` such as "The user changed concurrently. Reload and retry."
- **AND** the other request's values are kept

#### Scenario: Failed role step rolls back the profile
- **WHEN** an edit's profile update succeeds but its role update fails
- **THEN** the profile change is rolled back and the user's API keys stay active

### Requirement: Admin password reset
`POST /api/users/{userId}/reset-password` SHALL set a new password from `newPassword`, which SHALL be required and at least 8 characters. The user SHALL have to change it at their next sign-in. The reset SHALL clear the user's refresh token, make their existing access tokens fail on the next request, close their open realtime connections, revoke all their API keys, and record a `PasswordChanged` security event. Success SHALL return 204. An unknown user SHALL return 404 with no body.

#### Scenario: Reset a password
- **WHEN** an Admin resets a signed-in user's password to "Temp#Pass9"
- **THEN** the server returns 204
- **AND** the user's old access token returns 401 and their API keys are revoked
- **AND** the user must change the password when they next sign in

#### Scenario: Unknown user
- **WHEN** an Admin resets the password of an id that does not exist
- **THEN** the server returns 404 with no body

### Requirement: Rejected reset password
A reset password that ASP.NET Identity rejects SHALL return 400 with Identity's messages in `detail`. The server SHALL check the password before changing the account, and SHALL save the new password, the forced change, the cleared refresh token and the new security stamp together. A rejected reset SHALL leave the account unchanged: the old password SHALL still sign them in, and none of the reset's refresh-token, access-token, API key, connection or event effects SHALL happen.

#### Scenario: Identity rejects the new password
- **WHEN** an Admin resets a password to "password1", which has no uppercase letter or symbol
- **THEN** the server returns 400 with Identity's messages in `detail`
- **AND** the user's previous password still signs them in
- **AND** their API keys stay active and no `PasswordChanged` event is recorded

### Requirement: Users page
The Admin-only Users page at `/admin/users` (guarded as `app-shell` describes) SHALL list users in a table with Name, Email, Role, Status, Created, Last Login and Actions columns. Name SHALL be first and last name joined, or "-" when both are empty. Status SHALL read "Active" or "Disabled". Name, Email and Created SHALL be sortable on the server, with email ascending as the default. It SHALL page on the server, 25 rows per page by default. With no users it SHALL show "No users found.".

#### Scenario: Default view
- **WHEN** an Admin opens `/admin/users`
- **THEN** the first 25 users appear sorted by email ascending

#### Scenario: Empty list
- **WHEN** the server returns no users
- **THEN** the page shows "No users found."

### Requirement: Users page actions
Each row SHALL offer Edit, Reset PW and Disable. Disable SHALL ask for confirmation, and SHALL be unavailable on the Admin's own row and on rows already disabled. After a successful action the list SHALL refresh and a success message SHALL appear. When Admins edit their own account, the client SHALL refresh its session token so the new roles apply.

#### Scenario: Own row
- **WHEN** an Admin views their own row
- **THEN** the Disable button is disabled

#### Scenario: Confirm deactivation
- **WHEN** an Admin clicks Disable on another user's row and confirms in the "Deactivate User" dialog
- **THEN** the client sends `DELETE /api/users/{id}` and shows "User deactivated"

### Requirement: Users page dialogs
New user SHALL open a dialog for first name, last name, email, password and role, with "User" preselected. It SHALL say the new user must change their password on first sign-in. Edit SHALL open a dialog for names, email, a checkbox per role and an "Account Disabled" checkbox. Reset PW SHALL ask for a new password of at least 8 characters.

#### Scenario: Create from the page
- **WHEN** an Admin fills in the New user dialog and submits it
- **THEN** the client posts to `/api/users`, closes the dialog, shows "User created" and refreshes the list

#### Scenario: Edit prefills
- **WHEN** an Admin clicks Edit on a disabled user who holds "User"
- **THEN** the dialog opens with "User" checked, "Admin" unchecked and "Account Disabled" checked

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
