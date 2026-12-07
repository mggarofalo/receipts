# Design

## Decisions

- **One rule, reused (Presentation).** `AuthController.IntrospectToken` calls `JwtSecurityStampValidator.EvaluateAsync` with the token's subject and stamp after `ITokenService.IntrospectAccessToken` accepts the signature and lifetime. That is the method the JWT bearer `OnTokenValidated` handler and the realtime hub already use, so introspection and authentication cannot disagree. *Alternative:* add the checks inside `TokenService` (Infrastructure). Rejected: it would duplicate the rule the API layer owns.
- **Stamp travels in the result (Application).** `TokenIntrospectionResult` gains `SecurityStamp`, read from the `AuthClaimTypes.SecurityStamp` claim. It is not returned to the caller.
- **Refresh tokens use Identity's lockout check.** `UserManager.IsLockedOutAsync` covers both an Admin disable and a temporary failed-login lockout, as the refresh endpoint does.
