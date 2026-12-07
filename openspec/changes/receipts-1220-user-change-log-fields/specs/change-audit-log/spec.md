## MODIFIED Requirements

### Requirement: User account changes
Changes to user accounts SHALL be recorded as entries with `entityType` `ApplicationUser` that list only `Id`, `UserName`, `Email`, `EmailConfirmed`, `PhoneNumber`, `PhoneNumberConfirmed`, `TwoFactorEnabled`, `LockoutEnabled`, `LockoutEnd`, `FirstName`, `LastName`, `MustResetPassword` and `CreatedAt`. No other account column SHALL appear in any entry. A save that changes none of these fields SHALL write no entry, and a role-membership change SHALL write no entry of its own.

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
- **THEN** no change entry is written for the role membership
