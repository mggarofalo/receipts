# One rejection exception base and one problem mapping table

Date: 2026-11-27. Status: accepted (batch 1). Tracking: governance task pool B7.

## Context

Application and Infrastructure signal business rejections with four exception types that carry
an HTTP status: `TaxonomyException` (143 throw sites), `EnvelopeException` (5),
`NormalizationCatalogException` (22) and `NormalizationAiException` (18). Thirty-six catch blocks
in 16 controllers and `GlobalExceptionHandlerMiddleware` each translate them to RFC 9457
problems, and the translations disagree:

- the middleware titles a Taxonomy 403 "Conflict", omits `type` and drops extensions;
- the middleware has no case for `NormalizationAiException`, so an uncaught one becomes a 500;
- some controllers keep 409 extensions and others drop them.

Twelve Infrastructure catches select on the concrete type, so the four types must stay distinct.

Two independent designs were compared and synthesised. Both proposed a shared base type. They
differed on ownership: one kept controller catches, and the other let the middleware own
translation and squash undeclared statuses to 400 by reading endpoint metadata.

## Decision

- `Application.Exceptions.RejectionException(status, detail, code?, extensions?)` is the base of
  the four types. They keep their constructors; `StatusCode` is renamed `Status`.
- `API.Http.ApiProblem` is the one status → title/type table. `ForbiddenProblem` and
  `ServiceUnavailableProblem` use it. `ApiProblem.ToProblemDetails(RejectionException)` gives the
  full document, which the middleware uses for every subtype. Typed overloads
  (`BadRequest(e)`, `NotFound(e)`, `Conflict(e)`, `Forbidden(e, fallbackCode)`,
  `ServiceUnavailable(e)`) are what controllers use inside their existing switches.
- Controller switches stay. Their `Results<…>` signatures drive the OpenAPI contract. Some
  endpoints deliberately collapse statuses or rewrite text (ChatGPT connection, category
  mappings, historical requests), and the 403 `code` is chosen per route.

Metadata-driven squashing in the middleware was rejected for now. Endpoints carry bare
`[ProducesResponseType(403)]` attributes while answering 403 rejections with 400, so the
metadata cannot tell the middleware what the controller actually sends.

## Consequences

- Wire changes are fixes or additions only: middleware 403s are titled "Forbidden", middleware
  problems gain `type` and extensions, an uncaught `NormalizationAiException` keeps its status,
  and controller 409s that dropped extensions now carry them.
- A reflection test fails when a new exception type carries a status without deriving from
  `RejectionException`.
- Owner decisions remain open: the `_ => BadRequest` collapses, 502 `invalid_output` falling to
  409, and the two administrator 403 codes (`admin_required` / `enabled_admin_required`).
