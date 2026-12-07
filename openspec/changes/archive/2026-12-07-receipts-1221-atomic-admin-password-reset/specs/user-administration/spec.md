## MODIFIED Requirements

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
