## MODIFIED Requirements

### Requirement: User account changes
Changes to user accounts SHALL be recorded as entries with `entityType` `ApplicationUser` that list only `Id`, `UserName`, `Email`, `EmailConfirmed`, `PhoneNumber`, `PhoneNumberConfirmed`, `TwoFactorEnabled`, `LockoutEnabled`, `LockoutEnd`, `FirstName`, `LastName`, `MustResetPassword`, `CreatedAt` and the `Roles` field below. No other account column SHALL appear in any entry. A save that changes none of these fields SHALL write no entry.

#### Scenario: Admin edits a name
- **WHEN** an Admin changes a user's first name
- **THEN** an `ApplicationUser` `Update` entry is written for that user's id, listing `FirstName`

#### Scenario: Sign-in
- **WHEN** a user signs in
- **THEN** no `ApplicationUser` entry is written

#### Scenario: Password change
- **WHEN** a user changes their password
- **THEN** no change entry names `PasswordHash`, `SecurityStamp`, `ConcurrencyStamp`, `RefreshToken`, `RefreshSessionId`, `RefreshTokenExpiresAt`, `AccessFailedCount` or `LastLoginAt`

#### Scenario: New user
- **WHEN** an Admin creates a user with a password
- **THEN** the `ApplicationUser` `Create` entry lists only the listed fields

#### Scenario: Role added
- **WHEN** an Admin adds the Admin role to a user
- **THEN** no entry for that user lists `SecurityStamp` or `ConcurrencyStamp`, and the membership is recorded as described in "Role membership changes"

## ADDED Requirements

### Requirement: Role membership changes
A change to a user's roles SHALL write an `ApplicationUser` `Update` entry for that user with a `Roles` field. Its `OldValue` and `NewValue` SHALL be the roles before and after, sorted and joined with ", ". The entry SHALL be written in the same transaction as the membership change.

#### Scenario: Admin role granted
- **WHEN** an Admin adds the Admin role to a user who has the User role
- **THEN** an `ApplicationUser` `Update` entry for that user lists `Roles` with `OldValue` "User" and `NewValue` "Admin, User"
