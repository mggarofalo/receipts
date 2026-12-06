# api-keys Specification

## Purpose

Defines API keys: long-lived secrets that let a script or integration call the Receipts API as the user who created them. It covers creating, listing and revoking keys through `/api/apikeys`, how a key authenticates through the `X-API-Key` header and what it may do, key expiry, rate-limit exemption, and the client's API Keys page. It does not cover browser sign-in and tokens (see `authentication`), disabling users or resetting their passwords, which also revokes their keys (see `user-administration`), or the security log and its event list (see `security-audit-log`).

## Requirements

### Requirement: Create a key
`POST /api/apikeys` SHALL let any authenticated user create a key for themselves, with `name`, an optional `expiresAt` and an optional `bypassRateLimit` (default false). It SHALL return 200 with `id`, `name`, `rawKey`, `createdAt`, `expiresAt` and `bypassRateLimit`. The raw key SHALL be 32 random bytes in Base64 (44 characters). The server SHALL NOT be able to return the raw key again, and a database copy of a key SHALL NOT authenticate.

#### Scenario: Create a key with an expiry
- **WHEN** a user creates a key named "Paperless Integration" with `expiresAt` 2027-01-01T00:00:00Z
- **THEN** the server returns 200 with a 44-character `rawKey`, that name and that expiry

#### Scenario: Expiry in the past
- **WHEN** a user creates a key with `expiresAt` 2020-01-01T00:00:00Z
- **THEN** the server returns 200, and the key never authenticates

#### Scenario: Raw key not shown again
- **WHEN** the user lists their keys after creating one
- **THEN** the listed key has no `rawKey`

### Requirement: Only Admins create rate-limit-exempt keys
A request with `bypassRateLimit` true SHALL succeed only for a caller with the Admin role. Any other caller SHALL receive 403 with no body and no key SHALL be created.

#### Scenario: User asks for an exempt key
- **WHEN** a user with only the "User" role creates a key with `bypassRateLimit` true
- **THEN** the server returns 403 and no key is created

#### Scenario: Admin creates an exempt key
- **WHEN** an Admin creates a key with `bypassRateLimit` true
- **THEN** the server returns 200 with `bypassRateLimit` true

### Requirement: List your own keys
`GET /api/apikeys` SHALL return 200 with the caller's own keys that are not revoked, including expired ones. Each entry SHALL have `id`, `name`, `createdAt`, `lastUsedAt`, `expiresAt`, `isRevoked` and `bypassRateLimit`. It SHALL never include another user's keys, a raw key or a hash. A user with no keys SHALL get an empty array.

#### Scenario: Revoked keys are hidden
- **WHEN** a user has one active key, one expired key and one revoked key
- **THEN** the list contains the active and the expired key only

#### Scenario: Another user's keys
- **WHEN** user A lists keys and user B has 3 keys
- **THEN** none of user B's keys appear

### Requirement: Revoke a key
`DELETE /api/apikeys/{id}` SHALL mark the caller's own key as revoked and return 204. A revoked key SHALL stop authenticating on the next request. When the id is unknown or belongs to another user, the server SHALL return 404 with a problem document. Revoking a key that is already revoked SHALL return 204 again. Revocation cannot be undone.

#### Scenario: Revoke own key
- **WHEN** a user revokes their key and a script then calls the API with it
- **THEN** the revoke returns 204 and the script's call returns 401

#### Scenario: Another user's key
- **WHEN** user A tries to revoke a key that belongs to user B
- **THEN** the server returns 404 and user B's key keeps working

### Requirement: Authenticate with the X-API-Key header
A caller SHALL send a key in the `X-API-Key` header. When that header is present, the server SHALL use only the key and SHALL ignore any Bearer token. A key SHALL authenticate only when it is stored, not revoked, and its `expiresAt` is empty or later than now, and when its owner exists and is not locked out or disabled. Otherwise a protected endpoint SHALL return 401 without a body. An empty header SHALL authenticate no one.

#### Scenario: Valid key
- **WHEN** a script sends `X-API-Key` with an active key to `GET /api/receipts`
- **THEN** the request is handled as the key's owner

#### Scenario: Expired key
- **WHEN** a script sends a key whose `expiresAt` was yesterday
- **THEN** the server returns 401

#### Scenario: Invalid key beside a valid token
- **WHEN** a request carries an invalid `X-API-Key` and a valid Bearer access token
- **THEN** the server returns 401

#### Scenario: Owner disabled
- **WHEN** a script sends a key whose owner is currently locked out
- **THEN** the server returns 401

### Requirement: A key acts as its owner with current roles
A request authenticated with a key SHALL act as the key's owner. Its roles SHALL be read from the owner's account on every request, so a demotion takes effect at once: the key keeps working for ordinary endpoints and Admin endpoints return 403. A key request SHALL NOT be subject to the must-reset-password gate (see `authentication`). A key SHALL NOT open real-time hub connections (see `realtime-updates`). Changes made with a key SHALL record the key's id alongside the owner in the change audit.

#### Scenario: Owner demoted
- **WHEN** an Admin's key is used after the owner loses the Admin role
- **THEN** a call to an Admin-only endpoint returns 403 and a call to `GET /api/receipts` succeeds

### Requirement: Account events revoke keys
A key revoked by an account action that `user-administration` defines, such as an administrator password reset or disabling the account, SHALL stop authenticating and SHALL stay revoked. A user changing their own password SHALL NOT revoke their keys.

#### Scenario: Password reset by an administrator
- **WHEN** an Admin resets a user's password
- **THEN** every key that user held returns 401 on its next use

#### Scenario: Own password change
- **WHEN** a user changes their own password
- **THEN** their keys keep working

### Requirement: Last-used time
Each use of a stored, unrevoked, unexpired key SHALL set its `lastUsedAt`, at most once per minute per key. This SHALL happen even when the request is then refused because the owner is missing, locked out or disabled. This update SHALL NOT write a change-audit entry.

#### Scenario: Owner locked out
- **WHEN** a key whose owner is locked out is used at 09:00
- **THEN** the request returns 401 and the key's `lastUsedAt` becomes 09:00

#### Scenario: Throttled update
- **WHEN** a key is used at 10:00:00 and again at 10:00:30
- **THEN** `lastUsedAt` stays 10:00:00

### Requirement: Rate limits for keys
The `/api/apikeys` endpoints SHALL use the `api-key` policy: 10 requests per fixed 1-minute window for each authenticated user, or for each IP address when unauthenticated, read from `RateLimiting:ApiKey`. A key created with `bypassRateLimit` SHALL be exempt from the global limit and from every named policy. Any other key SHALL be limited like its owner's other requests. A refused request SHALL return 429 in the shape `api-conventions` defines.

#### Scenario: Exempt key
- **WHEN** a script with a `bypassRateLimit` key sends 500 requests in one minute
- **THEN** none of them returns 429

#### Scenario: Ordinary key over the global limit
- **WHEN** a script with an ordinary key exceeds the global limit
- **THEN** further requests return 429

### Requirement: Key activity is recorded in the security log
The server SHALL record key creation, key revocation and each request a key authenticates in the security log, whose events and fields `security-audit-log` defines. A key that matches no stored key SHALL NOT be recorded. A failure to record SHALL NOT change the response.

#### Scenario: Unknown key
- **WHEN** a request sends an `X-API-Key` that matches no key
- **THEN** the server returns 401 and no security log event is written

### Requirement: API Keys page
Every signed-in user SHALL reach an API Keys page at `/api-keys` from the user menu. It SHALL list their keys with sortable Name, Created, Last Used, Expires and Status columns, showing a dash for a missing date. Status SHALL be Revoked, Expired when the expiry has passed, or Active. The page SHALL offer a name search, a status filter (All statuses, Active, Expired, Revoked) and pagination. The Revoked badge and filter SHALL show nothing, because the list omits revoked keys.

#### Scenario: Revoked filter
- **WHEN** the user has one active key and one revoked key and picks the Revoked status filter
- **THEN** the page shows "No matching keys."

#### Scenario: Expired key
- **WHEN** the user has a key whose `expiresAt` is 2020-01-01
- **THEN** its row shows an Expired badge and no Revoke button

### Requirement: API Keys page empty and error states
The API Keys page SHALL show "No API keys yet." when the user has no keys and "No matching keys." when the filters hide every key. When loading fails, it SHALL show "Couldn't load API keys." with a retry, and SHALL NOT claim the user has no keys.

#### Scenario: No keys
- **WHEN** the user has no keys
- **THEN** the page shows "No API keys yet." and the New API key button

#### Scenario: Filters hide everything
- **WHEN** the user searches for "zzz" and no key name contains it
- **THEN** the page shows "No matching keys."

#### Scenario: Load failure
- **WHEN** the key list request fails
- **THEN** the page shows "Couldn't load API keys." with a retry button

### Requirement: Create a key from the page
New API key, or the new-item shortcut, SHALL open a Create API Key dialog with a required Name, an optional Expiration Date and, for Admins only, a Bypass rate limiting checkbox. On success, the dialog SHALL be replaced by an API Key Created dialog that shows the raw key with "Save this key now. You won't be able to see it again." and a Copy to Clipboard button. A failed create SHALL show "Failed to create API key."

#### Scenario: Non-admin form
- **WHEN** a user without the Admin role opens the dialog
- **THEN** there is no Bypass rate limiting checkbox

#### Scenario: Key shown once
- **WHEN** a key is created and the API Key Created dialog is closed
- **THEN** the raw key cannot be shown again on the page

### Requirement: Revoke a key from the page
Active rows SHALL have a Revoke button that opens a confirmation dialog: "This action cannot be undone. The API key will be immediately invalidated." Confirming SHALL revoke the key, show "API key revoked." and refresh the list. Cancel or Escape SHALL close the dialog without revoking. A failure SHALL show "Failed to revoke API key."

#### Scenario: Confirm revoke
- **WHEN** the user presses Revoke on a row and confirms
- **THEN** the key is revoked, "API key revoked." appears, and the key leaves the list
