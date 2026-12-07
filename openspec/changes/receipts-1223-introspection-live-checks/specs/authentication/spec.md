## MODIFIED Requirements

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

## ADDED Requirements

### Requirement: Introspection applies the live account checks
Introspection SHALL report a token active only when the token's user exists and is not disabled or locked out. An access token SHALL also need the user's current security stamp, as request authentication requires.

#### Scenario: Stamp rotated by an Admin reset
- **WHEN** an Admin resets a user's password and a caller introspects that user's earlier access token
- **THEN** the response is 200 with `active` false
