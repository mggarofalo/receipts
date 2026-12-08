# authentication Specification

## Purpose

Defines how a person signs in to Receipts and how their browser session is kept, checked and ended. It covers the `/api/auth` endpoints (login, refresh, logout, revoke, introspect, change-password), access and refresh tokens, per-request token checks, account lockout, the must-reset-password gate, rate limits on these endpoints, and the client's Sign In and Change Password pages, route guard and token refresh. It does not cover API keys (see `api-keys`), creating, disabling or resetting users and changing roles (see `user-administration`), the security log and its event list (see `security-audit-log`), real-time hub connections (see `realtime-updates`), or the global request rate limit (see `api-conventions`).

## Requirements

### Requirement: Sign in with email and password
`POST /api/auth/login` SHALL accept anonymous callers with a body of `email` and `password`. On success it SHALL return 200 with `accessToken`, `refreshToken`, `expiresIn` 3600, `tokenType` "Bearer", `mustResetPassword`, and `scope`, which lists the user's roles separated by spaces. A successful sign-in SHALL reset the failed-attempt count, record the last login time, and start a new refresh session that expires after 30 days.

#### Scenario: Successful sign-in
- **WHEN** a user with the role "User" signs in with the correct email and password
- **THEN** the server returns 200 with an access token, a refresh token, `expiresIn` 3600, `tokenType` "Bearer" and `scope` "User"
- **AND** the user's last login time is set to now

#### Scenario: User who must reset their password
- **WHEN** a user whose account is marked must-reset-password signs in correctly
- **THEN** the server returns 200 with `mustResetPassword` true, and the access token carries `must_reset_password` "true"

### Requirement: Failed sign-in does not reveal which part was wrong
An unknown email and a wrong password SHALL both return 401 with an OAuth error body: `error` "invalid_grant" and `error_description` "Invalid email or password". The unknown-email path SHALL take about as long as a password check, so timing does not reveal which emails exist. If the new session cannot be saved, the server SHALL return the same 401 and no tokens.

#### Scenario: Unknown email
- **WHEN** someone signs in with "nobody@example.com", which has no account
- **THEN** the server returns 401 with `error` "invalid_grant" and `error_description` "Invalid email or password"

#### Scenario: Wrong password
- **WHEN** a known user signs in with the wrong password
- **THEN** the server returns the same 401 body as for an unknown email

### Requirement: Account lockout after repeated failures
After 5 consecutive wrong passwords, the server SHALL lock the account for 15 minutes. The attempt that reaches the limit, and every sign-in to a locked or disabled account, SHALL return 401 with `error` "invalid_grant" and `error_description` "Account is locked. Try again later or contact an administrator." The server SHALL check the lock before the password. A successful sign-in SHALL reset the count to zero.

#### Scenario: Fifth wrong password
- **WHEN** a user enters a wrong password for the fifth time in a row
- **THEN** the server returns 401 with the "Account is locked" description

#### Scenario: Correct password during lockout
- **WHEN** a locked user enters the correct password within the 15 minutes
- **THEN** the server returns 401 with the "Account is locked" description and no tokens
- **AND** the attempt does not extend the lockout

#### Scenario: Success clears the count
- **WHEN** a user enters 4 wrong passwords and then the correct one
- **THEN** sign-in succeeds and the failed-attempt count returns to 0

### Requirement: Access token contents
An access token SHALL be a JWT signed with HMAC-SHA256 and valid for 1 hour, with the configured issuer and audience (defaults "receipts-api" and "receipts-app"). It SHALL carry the user's id, email and roles, a unique token id, the user's current security stamp, and the refresh session id. It SHALL carry `must_reset_password` "true" only when the user must reset their password.

#### Scenario: Token for an Admin
- **WHEN** an Admin signs in
- **THEN** the access token carries the Admin role, the user's current security stamp and an expiry 1 hour after issue

### Requirement: Token lifetime and signing key
The server SHALL apply no clock skew, so it refuses an access token from the second it expires. The API SHALL refuse to start when `Jwt:Key` is missing or shorter than 32 UTF-8 bytes.

#### Scenario: Expired access token
- **WHEN** a request carries an access token that expired one second ago
- **THEN** the server returns 401

#### Scenario: Short signing key
- **WHEN** the API starts with a `Jwt:Key` of 20 characters
- **THEN** startup fails with an error naming `Jwt:Key` and the 32-byte minimum

### Requirement: Every request re-checks the token against the account
On every request with an access token, the server SHALL load the user. It SHALL return 401 without a body when the token has no subject or no security stamp, when the user no longer exists, when the account is locked or disabled, or when the token's stamp differs from the user's current stamp. Password changes, administrator resets, disabling and role changes rotate the stamp (see `user-administration`).

#### Scenario: Password changed on another device
- **WHEN** a user changes their password on a laptop and their phone then sends a request with its unexpired access token
- **THEN** the phone's request returns 401

#### Scenario: Account disabled
- **WHEN** an administrator disables a user who holds an unexpired access token
- **THEN** that user's next request returns 401

### Requirement: One refresh session per user
The server SHALL keep at most one refresh token per user. It SHALL store the token so that a database copy of it cannot be used to refresh. A sign-in or a password change SHALL replace it with a new token and a new session id. The replaced token SHALL no longer refresh.

#### Scenario: Sign-in on a second device
- **WHEN** a user signed in on a laptop then signs in on a phone
- **THEN** the laptop's refresh token returns 401 the next time it is used

#### Scenario: Stored value is not a token
- **WHEN** someone sends the value stored in the database for a user's refresh token to the refresh endpoint
- **THEN** the server returns 401

### Requirement: Refresh rotates the tokens
`POST /api/auth/refresh` SHALL accept anonymous callers with a body of `refreshToken`. When the token matches the user's stored token and has not expired, the server SHALL return 200 with a new token pair in the same shape as sign-in. The new refresh token SHALL keep the session id and SHALL expire 30 days later. The old refresh token SHALL stop working.

#### Scenario: Rotation
- **WHEN** a client refreshes with a valid refresh token
- **THEN** it receives 200 with a new token pair, and a second refresh with the old token returns 401

### Requirement: Refused refresh
The refresh endpoint SHALL return 401 without a body when the token is unknown, replaced, revoked or expired, or when the account is locked or disabled. A lockout SHALL leave the stored token in place. When two refreshes with the same token race, only one SHALL succeed and the other SHALL return 401.

#### Scenario: Expired refresh token
- **WHEN** a client refreshes with a token issued 31 days ago
- **THEN** the server returns 401 without a body

#### Scenario: Temporarily locked account
- **WHEN** a user's account is in a failed-login lockout and their client refreshes
- **THEN** the server returns 401, and the same refresh token works after the lockout ends

#### Scenario: Two tabs refresh at once
- **WHEN** two requests refresh with the same token at the same moment
- **THEN** one returns 200 with new tokens and the other returns 401

### Requirement: Sign out
`POST /api/auth/logout` SHALL require authentication and SHALL return 204. For an access-token caller, it SHALL clear the stored refresh token only when it belongs to the session named in the caller's token. Sign-out SHALL NOT rotate the security stamp, so the access token keeps working until it expires. A caller authenticated only with an API key SHALL get 204 with no change.

#### Scenario: Sign out
- **WHEN** a signed-in user signs out
- **THEN** the server returns 204 and their refresh token no longer refreshes
- **AND** their access token still works until it expires

#### Scenario: Old session signs out after a new sign-in
- **WHEN** a user signs in on device B after device A, and device A then signs out with its own access token
- **THEN** device B's refresh token keeps working

#### Scenario: API key caller
- **WHEN** a script calls logout with only an `X-API-Key` header
- **THEN** the server returns 204 and the user's browser session is unchanged

### Requirement: Revoke a refresh token
`POST /api/auth/revoke` SHALL require authentication, SHALL take a body of `token` with an optional `tokenTypeHint`, and SHALL always return 200 with no body, as RFC 7009 requires. When the token is a current refresh token, the server SHALL clear it. Revocation SHALL NOT rotate the security stamp, so issued access tokens stay valid until they expire.

#### Scenario: Revoke a current refresh token
- **WHEN** an authenticated caller revokes a user's current refresh token
- **THEN** the server returns 200 and that refresh token returns 401 on its next use

#### Scenario: Unknown token
- **WHEN** an authenticated caller revokes "not-a-token"
- **THEN** the server returns 200 and nothing changes

### Requirement: Introspect a token
`POST /api/auth/introspect` SHALL require authentication and SHALL always return 200 (RFC 7662). With `tokenTypeHint` "refresh_token", a stored, unexpired refresh token SHALL be active (given the live account checks) with `tokenType` "refresh_token". Otherwise an access token SHALL be active (given the live account checks) when its signature, issuer, audience and lifetime are valid, with `tokenType` "Bearer" and `iat`. An active result SHALL include `scope`, `username`, `exp` and `sub`.

#### Scenario: Valid access token
- **WHEN** an authenticated caller introspects an unexpired access token for an Admin
- **THEN** the response is 200 with `active` true, `tokenType` "Bearer" and `scope` "Admin"

#### Scenario: Expired access token
- **WHEN** an authenticated caller introspects an access token that expired yesterday
- **THEN** the response is 200 with `active` false

#### Scenario: Unknown refresh token
- **WHEN** an authenticated caller introspects "not-a-token" with `tokenTypeHint` "refresh_token"
- **THEN** the response is 200 with `active` false

#### Scenario: Access token after a password change
- **WHEN** a user changes their password and a caller introspects an access token issued before the change
- **THEN** the response is 200 with `active` false

#### Scenario: Locked-out user
- **WHEN** a caller introspects an unexpired access token or refresh token of a user who is disabled or locked out
- **THEN** the response is 200 with `active` false

### Requirement: Change password validation
`POST /api/auth/change-password` SHALL require authentication and SHALL take `currentPassword` and `newPassword`. It SHALL return 400 with a validation problem document when `currentPassword` is empty, `newPassword` is under 8 characters, or the two are equal. The new password SHALL also need an uppercase letter, a lowercase letter, a digit and a symbol. A wrong current password or a weak password SHALL return 400 with `error` "invalid_request" and the reasons joined by "; ".

#### Scenario: Wrong current password
- **WHEN** a user submits a current password that is wrong
- **THEN** the server returns 400 with `error` "invalid_request" and `error_description` "Incorrect password."

#### Scenario: Same password
- **WHEN** a user submits the same value for both fields
- **THEN** the server returns 400 with a validation problem saying the new password must be different

#### Scenario: Missing character classes
- **WHEN** a user submits "abcdefgh" as the new password
- **THEN** the server returns 400 with `error` "invalid_request" and a description that names the missing digit, uppercase and non-alphanumeric characters

### Requirement: Successful password change
On a successful change, the server SHALL clear the must-reset-password flag, rotate the security stamp, start a new refresh session, and close the user's open real-time connections. It SHALL return 200 with a new token pair and `mustResetPassword` false. If the new session cannot be saved, the server SHALL return 401, and the new password stays in effect.

#### Scenario: Successful change
- **WHEN** a user changes their password from "OldPass1!" to "NewPass2!"
- **THEN** the server returns 200 with new tokens and `mustResetPassword` false
- **AND** access tokens issued before the change return 401 on their next request

### Requirement: Must-reset-password gate
While an authenticated request carries `must_reset_password` "true", the server SHALL refuse every path except `/api/auth/change-password` and `/api/auth/logout` with 403 and a problem document whose `detail` is "Password change required". The gate SHALL read only the token claim, so a request authenticated with an API key is not gated.

#### Scenario: Blocked request
- **WHEN** a user who must reset their password requests `GET /api/receipts`
- **THEN** the server returns 403 with `detail` "Password change required"

#### Scenario: Allowed paths
- **WHEN** the same user calls `POST /api/auth/change-password` or `POST /api/auth/logout`
- **THEN** the request is handled normally

### Requirement: Rate limits on sign-in endpoints
Login, logout, revoke and introspect SHALL use the `auth` policy: 5 requests per fixed 1-minute window per client IP. Refresh and change-password SHALL use the `auth-sensitive` policy: 10 per fixed minute per signed-in user, or per IP when anonymous. Both add to the global limit and are read from `RateLimiting:Auth` and `RateLimiting:AuthSensitive`. A refused request SHALL return 429 in the shape `api-conventions` defines. A key created with `bypassRateLimit` SHALL be exempt (see `api-keys`).

#### Scenario: Sixth sign-in in a minute
- **WHEN** one IP address sends a sixth login request within the same minute
- **THEN** the server returns 429

#### Scenario: Two users behind one address
- **WHEN** two signed-in users behind the same IP address each send 10 change-password requests in one minute
- **THEN** none of those requests is refused by the `auth-sensitive` policy

### Requirement: Sign-in activity is recorded in the security log
The server SHALL record successful and failed sign-ins, sign-outs, password changes and refresh-token revocations in the security log, whose events and fields `security-audit-log` defines. A refresh SHALL NOT be recorded. A failure to record SHALL NOT change the response.

#### Scenario: Refresh is not logged
- **WHEN** a client refreshes its tokens
- **THEN** no security log event is written

### Requirement: Sign In page
The client SHALL show a Sign In page at `/login` with Email and Password fields. It SHALL require a valid email address and a password of at least 8 characters before it sends anything. A signed-in visitor SHALL be sent to `/`, or to `/change-password` when a reset is required. After a session ends because a refresh was refused, the page SHALL show "Your session expired. Please sign in again." once.

#### Scenario: Short password
- **WHEN** a person enters a 6-character password and presses Sign in
- **THEN** the page shows "Password must be at least 8 characters" and sends no request

#### Scenario: Already signed in
- **WHEN** a signed-in user opens `/login`
- **THEN** the client redirects to `/`

### Requirement: Sign In errors
For a refused sign-in, the Sign In page SHALL show the response's `error_description` when it has one, such as "Account is locked. Try again later or contact an administrator." for a locked account, and "Invalid email or password. Please try again." otherwise. It SHALL show "Too many sign-in attempts. Please wait and try again." for 429 and "Sign in is temporarily unavailable. Please try again." for a 5xx. It SHALL show separate messages for a timeout and for an unreachable server.

#### Scenario: Rate limited
- **WHEN** the login request returns 429
- **THEN** the page shows "Too many sign-in attempts. Please wait and try again." instead of the invalid-credentials message

#### Scenario: Server failure
- **WHEN** the login request returns 503
- **THEN** the page shows "Sign in is temporarily unavailable. Please try again." and keeps the entered email

#### Scenario: Locked account
- **WHEN** the login request returns 401 with `error_description` "Account is locked. Try again later or contact an administrator."
- **THEN** the page shows that message, not the invalid-credentials message

#### Scenario: Wrong password
- **WHEN** the login request returns 401 with `error_description` "Invalid email or password"
- **THEN** the page shows "Invalid email or password"

### Requirement: Protected routes
Every page inside the app layout SHALL require a signed-in user. With no stored access token, the client SHALL redirect to `/login`. When the session requires a password reset, it SHALL redirect to `/change-password`.

#### Scenario: Not signed in
- **WHEN** a visitor with no stored token opens `/receipts`
- **THEN** the client redirects to `/login`

#### Scenario: Reset required
- **WHEN** a signed-in user whose token carries `must_reset_password` opens `/`
- **THEN** the client redirects to `/change-password`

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

### Requirement: Client token refresh
The client SHALL send the stored access token as a Bearer header. When a request returns 401, the client SHALL refresh once and retry the request once, and concurrent requests SHALL share one refresh. When the refresh is refused, the client SHALL wait up to 1.5 seconds for another tab to store new tokens. Otherwise it SHALL clear the tokens and open `/login`, where "Your session expired. Please sign in again." and the toast "Session expired. Please log in again." can appear.

#### Scenario: Expired access token mid-session
- **WHEN** a request returns 401 and the refresh succeeds
- **THEN** the client retries the request once with the new access token and the user stays on the page

#### Scenario: Refresh refused
- **WHEN** a request returns 401, the refresh returns 401, and no other tab stores new tokens within 1.5 seconds
- **THEN** the client clears its tokens and opens `/login` with "Your session expired. Please sign in again."
- **AND** the toast "Session expired. Please log in again." may also appear

#### Scenario: Another tab rotated first
- **WHEN** the refresh returns 401 but another tab of the same session stores new tokens within 1.5 seconds
- **THEN** the client uses those tokens and the user stays signed in

### Requirement: Client sign-out and session changes
Signing out SHALL clear the stored tokens first, then call logout, then open `/login`. A 403 whose `detail` is "Password change required" SHALL mark the session as needing a reset. A sign-in or sign-out in another tab SHALL replace this tab's session and clear its cached data.

#### Scenario: Sign out in another tab
- **WHEN** the user signs out in one tab
- **THEN** the other open tabs drop the session and its cached data

#### Scenario: Reset required mid-session
- **WHEN** a request returns 403 with `detail` "Password change required"
- **THEN** the client redirects the user to `/change-password`

### Requirement: Introspection applies the live account checks
Introspection SHALL report a token active only when the token's user exists and is not disabled or locked out. An access token SHALL also need the user's current security stamp, as request authentication requires.

#### Scenario: Stamp rotated by an Admin reset
- **WHEN** an Admin resets a user's password and a caller introspects that user's earlier access token
- **THEN** the response is 200 with `active` false
