## ADDED Requirements

### Requirement: Acting Admin on account administration events
`UserRegistered`, `AccountDisabled`, `AccountEnabled` and `PasswordChanged` events caused by an Admin SHALL carry `metadataJson` `{"actorUserId":"<id>"}` naming the Admin. When the request authenticates more than one user, such as a JWT and an API key for different users, `metadataJson` SHALL be null.

#### Scenario: Admin resets a password
- **WHEN** Admin alice resets Bob's password
- **THEN** the `PasswordChanged` event has Bob's `userId` and `metadataJson` `{"actorUserId":"<alice's id>"}`
