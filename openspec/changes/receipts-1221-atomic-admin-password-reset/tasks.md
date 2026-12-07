## 1. Reset

- [x] 1.1 Validate the new password before changing anything; save the password, forced change, refresh token and stamp together
- [x] 1.2 Tests: rejected password changes nothing; success writes once and keeps the existing effects

## 2. Actor

- [x] 2.1 Admin-caused security events carry `actorUserId` in `metadataJson`, with a test

## 3. Close

- [ ] 3.1 Archive the change
