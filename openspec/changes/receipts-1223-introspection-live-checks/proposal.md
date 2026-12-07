# Proposal

## Why

`POST /api/auth/introspect` reported an access token active when its signature, issuer, audience and lifetime were valid. Request authentication also checks the account's live state: the token's security stamp must match, and the user must exist and not be disabled or locked out. So introspection could call a token active that every API call would refuse with 401. A refresh token was likewise reported active for a disabled or locked-out user, whom the refresh endpoint refuses.

## What Changes

- An access token is active only when it also passes the same live check request authentication uses (`JwtSecurityStampValidator.EvaluateAsync`): the subject exists, is not disabled or locked out, and the token's security stamp matches.
- A refresh token is inactive when its user is disabled or locked out.
- `TokenIntrospectionResult` carries the token's security stamp claim, so the controller can run that check.
- **Out of scope:** the introspection response shape, who may call it, and API keys.

`openapi/spec.yaml` does not change. No EF migration or data backfill.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `authentication`: modifies "Introspect a token" (new scenarios); adds "Introspection applies the live account checks".
