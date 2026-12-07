## MODIFIED Requirements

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
