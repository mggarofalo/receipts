# security-audit-log Specification

## Purpose

Defines the security log: the record of sign-in, session, API key and account events, who may read it through `/api/auth/audit`, how long it is kept, and the client's Security page at `/security`. Every signed-in user can read their own events; Admins can read everyone's. When each sign-in, token or API key event happens is defined by `authentication` and `api-keys`, and the account actions that write events are defined by `user-administration`. Changes to receipts and other business records are in `change-audit-log`.

## Requirements

### Requirement: Security event record
The server SHALL record each security event with `id`, `eventType`, `userId`, `apiKeyId`, `username`, `success`, `failureReason`, `ipAddress`, `userAgent`, `timestamp` and `metadataJson`. `eventType` SHALL be one of `Login`, `LoginFailed`, `Logout`, `ApiKeyUsed`, `ApiKeyCreated`, `ApiKeyRevoked`, `PasswordChanged`, `UserRegistered`, `AccountDisabled`, `TokenRevoked`, `RateLimitExceeded` and `AccountEnabled`. `ipAddress` and `userAgent` SHALL come from the request that caused the event.

#### Scenario: Successful sign-in
- **WHEN** jane@example.com signs in from 203.0.113.5 with a Firefox browser
- **THEN** a `Login` event is recorded with Jane's `userId`, `username` "jane@example.com", `success` true, `ipAddress` "203.0.113.5" and the Firefox user agent

### Requirement: Sign-in and session events
The server SHALL record `Login` for each successful sign-in and `LoginFailed` for each refused one. `LoginFailed` SHALL carry `success` false, the email as typed in `username`, and `failureReason` "Invalid credentials", "Account locked" or "Failed to persist session". For an unknown email, `userId` SHALL be null. The server SHALL also record `Logout`, `TokenRevoked`, and `PasswordChanged` for a user's own password change.

#### Scenario: Wrong password
- **WHEN** someone signs in as jane@example.com with the wrong password
- **THEN** a `LoginFailed` event is recorded with Jane's `userId`, `success` false and `failureReason` "Invalid credentials"

#### Scenario: Unknown email
- **WHEN** someone signs in as nobody@example.com, which has no account
- **THEN** a `LoginFailed` event is recorded with `userId` null, `username` "nobody@example.com" and `failureReason` "Invalid credentials"

#### Scenario: Disabled account
- **WHEN** a disabled user tries to sign in
- **THEN** a `LoginFailed` event is recorded with `failureReason` "Account locked"

### Requirement: API key events
The server SHALL record `ApiKeyUsed`, with the key's id in `apiKeyId`, each time a request authenticates with an API key. When the key's owner no longer exists, or is disabled or locked out, it SHALL be `success` false with `failureReason` "API key owner account no longer exists" or "API key owner account is disabled or locked out". The server SHALL record `ApiKeyCreated`, with `metadataJson` such as `{"bypassRateLimit":false}`, and `ApiKeyRevoked`, each with the key's id.

#### Scenario: Key used
- **WHEN** a script calls the API with a valid API key
- **THEN** an `ApiKeyUsed` event is recorded with the key's `apiKeyId` and `success` true

#### Scenario: Key of a disabled owner
- **WHEN** a request presents a valid key whose owner is disabled
- **THEN** an `ApiKeyUsed` event is recorded with `success` false and `failureReason` "API key owner account is disabled or locked out"

#### Scenario: Unrecognized key
- **WHEN** a request presents a revoked or unknown API key
- **THEN** no `ApiKeyUsed` event is recorded

### Requirement: Account administration events
The server SHALL record `UserRegistered` when an Admin creates a user, `AccountDisabled` when an Admin disables an account, `AccountEnabled` when an Admin re-enables one, and `PasswordChanged` when an Admin resets a user's password. Each SHALL be `success` true. `userId` SHALL be the affected user, not the Admin. `username` SHALL be the affected user's email, and `ipAddress` and `userAgent` SHALL be the Admin's. Role changes SHALL NOT record a security event.

#### Scenario: Admin disables a user
- **WHEN** an Admin disables bob@example.com
- **THEN** an `AccountDisabled` event is recorded with Bob's `userId` and `username` "bob@example.com"

#### Scenario: Role change
- **WHEN** an Admin adds the Admin role to Bob
- **THEN** no security event is recorded

### Requirement: Rate-limit events
When a request is refused by a rate limit, the server SHALL record `RateLimitExceeded` with `success` false, `failureReason` "Rate limit exceeded on {path}", and `metadataJson` holding the `path` and the `policy`. `username` SHALL be null. `userId` SHALL be the caller's id when the request was authenticated and null otherwise.

#### Scenario: Too many sign-in attempts
- **WHEN** an anonymous client exceeds the sign-in rate limit on `/api/auth/login`
- **THEN** a `RateLimitExceeded` event is recorded with `userId` and `username` null, `metadataJson` naming the path and policy, and `failureReason` "Rate limit exceeded on /api/auth/login"

### Requirement: Logging never blocks the request
A failure to write a security event SHALL NOT change the response of the request that caused it. The server SHALL log the failure and continue.

#### Scenario: Log store unavailable
- **WHEN** the security log cannot be written during a successful sign-in
- **THEN** the sign-in still returns its tokens

### Requirement: Read your own events
`GET /api/auth/audit/me` SHALL be open to any signed-in caller, by JWT or API key. It SHALL return only events whose `userId` is the caller's id; for an API key, that is the key's owner. A principal with no user id SHALL receive 401. Events with a null `userId`, such as a sign-in attempt for an unknown email, SHALL NOT appear.

#### Scenario: Own history
- **WHEN** Jane, an ordinary user, sends `GET /api/auth/audit/me`
- **THEN** the server returns 200 with Jane's events only

#### Scenario: Through an API key
- **WHEN** a request to `GET /api/auth/audit/me` authenticates with Jane's API key
- **THEN** the server returns Jane's events

### Requirement: Admins read all events and failures
`GET /api/auth/audit/recent` SHALL return every event and `GET /api/auth/audit/failed` SHALL return every event with `success` false. Both SHALL require the Admin role; a signed-in non-Admin SHALL receive 403 with no body. Failures SHALL include refused sign-ins, refused API key uses and rate-limit refusals.

#### Scenario: Ordinary user asks for all events
- **WHEN** a user with only the "User" role sends `GET /api/auth/audit/recent`
- **THEN** the server returns 403 with no body

#### Scenario: Failed attempts
- **WHEN** an Admin sends `GET /api/auth/audit/failed`
- **THEN** the response holds `LoginFailed`, failed `ApiKeyUsed` and `RateLimitExceeded` events, and no `Login` events

### Requirement: Paging and sorting the security log
All three security log routes SHALL return `data`, `total`, `offset` and `limit`, with `offset` 0 and `limit` 50 by default. `sortBy` SHALL accept `timestamp`, `eventType` and `success`, ignoring case, and `sortDirection` `asc` or `desc`. Without `sortBy` the newest events SHALL come first. A negative offset, a limit outside 1 to 500, or an unknown `sortBy` or `sortDirection` SHALL return 400 with a `detail`.

#### Scenario: Default order
- **WHEN** an Admin sends `GET /api/auth/audit/recent` with no sort
- **THEN** events come newest first

#### Scenario: Negative offset
- **WHEN** a caller sends `GET /api/auth/audit/me?offset=-1`
- **THEN** the server returns 400 with `detail` "offset must be non-negative"

#### Scenario: Limit too large
- **WHEN** a caller sends `GET /api/auth/audit/me?limit=501`
- **THEN** the server returns 400 with `detail` "limit must be between 1 and 500"

#### Scenario: Unsupported sort column
- **WHEN** a caller sends `GET /api/auth/audit/me?sortBy=ipAddress`
- **THEN** the server returns 400 with a `detail` that lists the allowed columns

### Requirement: Security events are kept for 180 days
A background job SHALL delete security events whose `timestamp` is more than 180 days old. It SHALL run when the server starts and then once a day. A failed run SHALL be logged and SHALL NOT stop later runs.

#### Scenario: Old event removed
- **WHEN** the daily run finds an event from 181 days ago and one from 179 days ago
- **THEN** it deletes the 181-day-old event and keeps the other

#### Scenario: A run fails
- **WHEN** one daily run fails because the database is unavailable
- **THEN** the next run still happens a day later

### Requirement: Security page
The client SHALL offer a Security page at `/security`, titled "Security log", to every signed-in user. It SHALL show a My Activity tab with the user's own events. Admins SHALL also see All Events and Failed Logins tabs; for anyone else the client SHALL NOT request the Admin-only routes. Each tab SHALL page on the server, 25 rows per page by default. The tabs SHALL share one sort, newest first by default, and a sort change SHALL return every tab to its first page.

#### Scenario: Ordinary user
- **WHEN** a user with only the "User" role opens `/security`
- **THEN** only the My Activity tab appears, and the client never calls `/api/auth/audit/recent` or `/api/auth/audit/failed`

#### Scenario: Admin
- **WHEN** an Admin opens `/security`
- **THEN** the My Activity, All Events and Failed Logins tabs appear

### Requirement: Security log table
The table SHALL show Timestamp, Event Type, Result, IP Address and User Agent, with the first three sortable. All Events and Failed Logins SHALL add a Username column. Event types SHALL show labels, such as "Login Failed" for `LoginFailed`. Result SHALL read "Success" or "Failed", and failed rows SHALL be highlighted. A row with a failure reason, metadata or user agent SHALL offer Details, which expands to show them. With no events it SHALL show "No auth audit entries found.".

#### Scenario: Expand a failure
- **WHEN** a user clicks Details on a `LoginFailed` row
- **THEN** the row expands to show "Failure reason: Invalid credentials" and the full user agent

#### Scenario: No events
- **WHEN** the current tab has no events
- **THEN** the table shows "No auth audit entries found."

### Requirement: Acting Admin on account administration events
`UserRegistered`, `AccountDisabled`, `AccountEnabled` and `PasswordChanged` events caused by an Admin SHALL carry `metadataJson` `{"actorUserId":"<id>"}` naming the Admin. When the request authenticates more than one user, such as a JWT and an API key for different users, `metadataJson` SHALL be null.

#### Scenario: Admin resets a password
- **WHEN** Admin alice resets Bob's password
- **THEN** the `PasswordChanged` event has Bob's `userId` and `metadataJson` `{"actorUserId":"<alice's id>"}`
