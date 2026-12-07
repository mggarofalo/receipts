# api-conventions Specification

## Purpose

API conventions are the rules every HTTP endpoint shares, whatever resource it serves. They cover the RFC 9457 error contract, request validation, correlation IDs, the global rate limit, CORS, API versioning, list paging parameters, the `X-Resource-Id` header, the health and enum-metadata endpoints, serving the built client, and how the React client turns failed responses into errors it can show. Sign-in, tokens, the auth-specific rate limits and the refused-refresh redirect to `/login` belong to `authentication`. The error pages and the first-5xx navigation belong to `app-shell`. Realtime notifications belong to `realtime-updates`.

## Requirements

### Requirement: Reasoned rejections are problem documents
Every 4xx or 5xx response that carries a reason SHALL be an RFC 9457 problem document with content type `application/problem+json`. It SHALL hold `type`, `title`, `status` and `detail`, with the reason in `detail`. For a 400, 403, 404, 409, 502 or 503, `title` SHALL be the reason phrase and `type` its RFC 9110 section link, apart from the exceptions below. Extra context SHALL be top-level extension members, and a rejection's code SHALL be `code`.

#### Scenario: Not found with a reason
- **WHEN** an endpoint rejects a request with 404 and a reason
- **THEN** the body has `title` "Not Found", `type` "https://tools.ietf.org/html/rfc9110#section-15.5.5" and the reason in `detail`

#### Scenario: Conflict with context
- **WHEN** an Admin deletes a card that 3 transactions reference
- **THEN** the server returns 409 with `title` "Conflict", a `detail` naming the reason, and a top-level `transactionCount` of 3

#### Scenario: Several reasons at once
- **WHEN** an Admin resets a password to one that breaks two password rules
- **THEN** the server returns 400 whose `detail` is both rule messages joined by a space, not a JSON array

### Requirement: Problem shape exceptions
A few responses SHALL differ from the standard problem shape. A 500 SHALL have `title` "An error occurred while processing your request.". A validation 400 SHALL have `title` "One or more validation errors occurred." or "Validation Error". A 429 SHALL have `type` "https://www.rfc-editor.org/rfc/rfc6585#section-4". The must-reset 403 SHALL carry `detail` "Password change required" and no `code`. Failed sign-in and change-password SHALL use the OAuth body below.

#### Scenario: Must reset password
- **WHEN** a user who must reset their password calls `GET /api/accounts`
- **THEN** the server returns 403 `application/problem+json` with `title` "Forbidden", `detail` "Password change required" and no `code`

#### Scenario: Failed sign-in
- **WHEN** a sign-in request has a wrong password
- **THEN** the server returns 401 with JSON `{"error":"invalid_grant","error_description":"Invalid email or password"}`, not a problem document

#### Scenario: Change password refused
- **WHEN** a change-password request has a new password that breaks a password rule
- **THEN** the server returns 400 with `error` "invalid_request" and the rule messages joined by "; " in `error_description`

### Requirement: Rejections with nothing to say are bodiless
A rejection with no useful reason SHALL have no body. This SHALL apply to a 401 for a missing or invalid credential, a 403 from an authorization policy, and a 404 for an id that does not exist.

#### Scenario: Missing id
- **WHEN** a user sends `GET /api/accounts/{id}` for an id that does not exist
- **THEN** the server returns 404 with no body

#### Scenario: Role check fails
- **WHEN** a User-role caller sends `DELETE /api/accounts/{id}`
- **THEN** the server returns 403 with no body

### Requirement: Request validation errors
The server SHALL validate the whole request, including every element of a batch body, before it runs the action or writes anything. A failure SHALL return 400 with `title` "One or more validation errors occurred.", an `errors` map from property path to messages, and a `detail` that joins the distinct messages with spaces. Batch element paths SHALL use their index, such as `[1].Amount`. A body that cannot be bound, such as malformed JSON, SHALL return the same shape.

#### Scenario: One bad element in a batch
- **WHEN** a user posts a batch of 3 transactions and the second has an invalid amount
- **THEN** the server returns 400 with an `errors` entry under a path starting `[1]`, and none of the 3 is saved

#### Scenario: Empty batch
- **WHEN** a user posts `[]` to a batch create endpoint
- **THEN** the server returns 400 with "Request body must contain at least one item."

#### Scenario: Null element
- **WHEN** a batch body contains a `null` element
- **THEN** the server returns 400 with "Request items must not be null."

#### Scenario: Absent repeatable query parameter
- **WHEN** a list request omits a repeatable filter parameter
- **THEN** it means "no filter" and is not rejected as an empty list

### Requirement: Exceptions map to statuses
An uncaught rejection SHALL return its own status with its message as `detail`, its extensions and its code. A concurrency conflict or a duplicate entity SHALL return 409 with the message as `detail`. A missing key SHALL return 404 with the message as `detail`. An invalid argument SHALL return 400 with `title` "Validation Error" and the message as `detail`, without the "(Parameter 'x')" suffix. A null or out-of-range argument SHALL be treated as an unexpected error, not as validation.

#### Scenario: Duplicate name
- **WHEN** a write fails because an entity with the same unique name already exists
- **THEN** the server returns 409 with the database rule's message in `detail`

#### Scenario: Out of range
- **WHEN** a handler throws an out-of-range argument error
- **THEN** the server returns 500, not 400

### Requirement: Unexpected errors hide their cause
Any other unhandled error SHALL return 500 with `title` "An error occurred while processing your request.", a new `errorId` and the request's `correlationId` as extensions. The response SHALL NOT include the exception message. The server SHALL log the error with the same `errorId` and correlation id. An error that happens after the response has started SHALL NOT get a problem appended.

#### Scenario: Server fault
- **WHEN** an endpoint throws an unexpected error with the message "connection string xyz"
- **THEN** the server returns 500 with an `errorId` and `correlationId`, and the body does not contain "connection string xyz"

### Requirement: Client-aborted requests
When the caller aborts a request and the work stops because of that, the server SHALL answer 499 with no body and SHALL NOT log an error.

#### Scenario: Browser navigates away
- **WHEN** a client cancels a long report request mid-flight
- **THEN** the server records status 499 with no problem body

### Requirement: Problems survive content negotiation
An error response SHALL still be written as `application/problem+json` when the caller's `Accept` header names a type the server cannot produce. A validation problem SHALL keep its validation shape in that case.

#### Scenario: Unsupported Accept
- **WHEN** a request with `Accept: text/csv` reaches an endpoint that throws a rejection
- **THEN** the server returns the rejection's status with the full problem document

### Requirement: Correlation IDs
Every response SHALL carry an `X-Correlation-ID` header. When the request has an `X-Correlation-ID` header, the server SHALL reuse its value. Otherwise it SHALL use the current trace id, or a new GUID when there is none. The value SHALL be attached to every log line for the request.

#### Scenario: Caller supplies an id
- **WHEN** a request carries `X-Correlation-ID: abc-123`
- **THEN** the response carries `X-Correlation-ID: abc-123`

#### Scenario: No id supplied
- **WHEN** a request has no correlation header
- **THEN** the response carries a generated `X-Correlation-ID`, and a 500 from that request has the same value as `correlationId`

### Requirement: Paging and sorting parameters
List endpoints that take `offset`, `limit`, `sortBy` and `sortDirection` SHALL check them in that order and return the first failure as 400 with a `detail`. A negative offset SHALL fail with "offset must be >= 0", or "offset must be non-negative" on the audit and YNAB endpoints. A limit outside 1 to the endpoint's maximum SHALL fail with "limit must be between 1 and {max}". `sortDirection` SHALL accept `asc` or `desc` in any case.

#### Scenario: Unknown sort column
- **WHEN** a user sends `GET /api/accounts?sortBy=color`
- **THEN** the server returns 400 with `detail` starting "Invalid sortBy 'color'. Allowed:" and listing the columns

#### Scenario: Bad direction
- **WHEN** a user sends `sortDirection=up`
- **THEN** the server returns 400 with `detail` "Invalid sortDirection 'up'. Allowed: asc, desc"

#### Scenario: Endpoint maximums
- **WHEN** a client sends `limit=201` to `GET /api/normalized-descriptions`, or `limit=501` to `GET /api/accounts`
- **THEN** the server returns 400 with "limit must be between 1 and 200" and "limit must be between 1 and 500" respectively

#### Scenario: Limit too large
- **WHEN** a user sends `GET /api/accounts?limit=501`
- **THEN** the server returns 400 with `detail` "limit must be between 1 and 500"

#### Scenario: First failure wins
- **WHEN** a request has `offset=-1` and `limit=0`
- **THEN** the `detail` is "offset must be >= 0"

### Requirement: Global rate limit
Every request SHALL count against a sliding-window limit per client IP address: 100 requests per minute, in 4 segments, by default, configurable under `RateLimiting:Global`. A caller whose API key has `BypassRateLimit` SHALL not be limited. A rejected request SHALL return 429 with a `Retry-After` header in whole seconds, at least 1, or 60 when unknown. Each rejection SHALL be written to the auth audit log as `RateLimitExceeded`.

#### Scenario: Limit exceeded
- **WHEN** one IP sends its 101st request within a minute
- **THEN** the server returns 429 with `Retry-After`, and an auth audit entry `RateLimitExceeded` names the path

#### Scenario: Rejection body
- **WHEN** a request is rejected by the rate limit
- **THEN** the body is a problem document with `title` "Too Many Requests", `detail` "Rate limit exceeded. Try again later.", `instance` set to the path and a `retryAfterSeconds` extension

#### Scenario: Bypass key
- **WHEN** a caller uses an API key created with `BypassRateLimit` true and sends 200 requests in a minute
- **THEN** none is rejected with 429

### Requirement: Cross-origin requests
The API SHALL allow cross-origin requests from any origin, with any method and any header.

#### Scenario: Preflight
- **WHEN** a browser on another origin sends a CORS preflight for `PUT /api/receipts/{id}`
- **THEN** the server allows the origin, the method and the requested headers

### Requirement: API versioning by header
The API SHALL read its version from the `api-version` request header. When the header is absent, version 1.0 SHALL be assumed. Responses SHALL report the supported versions. Version 1.0 SHALL be the only version.

#### Scenario: No version header
- **WHEN** a request has no `api-version` header
- **THEN** it is served as version 1.0

### Requirement: Resource id header
A non-DELETE response SHALL carry `X-Resource-Id` when the server can name the resource: the `Id` GUID of an MVC object result, or else a GUID `id` route value. A DELETE response SHALL never carry it. A route `id` that is not a GUID SHALL produce no header.

#### Scenario: Read by id
- **WHEN** a user sends `GET /api/accounts/{id}` for an existing account
- **THEN** the response carries `X-Resource-Id` equal to that id

#### Scenario: Delete
- **WHEN** an Admin deletes an account
- **THEN** the 204 response has no `X-Resource-Id`

### Requirement: Health checks
`GET /api/health` SHALL need no authentication. It SHALL return 200 with `{"status":"Healthy","database":true}` when the database accepts a connection, and 503 with `{"status":"Unhealthy","database":false}` when it does not. The host SHALL also expose `/health` and `/alive`; outside Development they SHALL answer with only the status word as plain text.

#### Scenario: Database down
- **WHEN** the database cannot be reached and a caller sends `GET /api/health`
- **THEN** the server returns 503 with `status` "Unhealthy" and `database` false

### Requirement: Enum labels
`GET /api/metadata/enums` SHALL require an authenticated caller and SHALL return display labels for four enum families: `adjustmentTypes`, `authEventTypes`, `auditActions` and `entityTypes`. Each entry SHALL be a `value` and a non-empty `label`, such as `LoyaltyRedemption` and "Loyalty Redemption". `entityTypes` SHALL include `NormalizedDescription`.

#### Scenario: Audit action labels
- **WHEN** a signed-in user requests the enum metadata
- **THEN** `auditActions` maps `Create` to "Created" and `Merge` to "Merged"

#### Scenario: Anonymous
- **WHEN** an unauthenticated caller requests the enum metadata
- **THEN** the server returns 401

### Requirement: JSON conventions
Request bodies SHALL bind property names without regard to case. Values of typed enum fields SHALL be read and written as camelCase strings. Fields that carry an enum name as a plain string SHALL accept it in any case and return the PascalCase name; an adjustment `type` and the `/api/metadata/enums` values are of this kind. Responses SHALL be compressed with Brotli or gzip when the caller accepts it, including over HTTPS.

#### Scenario: Enum in a body
- **WHEN** a client sends an adjustment with `"type": "storeCredit"`
- **THEN** the server accepts it and returns `"type": "StoreCredit"`

### Requirement: Serving the client
Outside Development the API host SHALL serve the built React client. A file under `/assets` that is not HTML SHALL be sent with `Cache-Control: public, max-age=31536000, immutable`. Every other file, `index.html` above all, SHALL be sent with `Cache-Control: no-cache` and an `ETag`. A GET for a path with no file extension that matches no endpoint SHALL return `index.html` with 200, so client routes load on refresh.

#### Scenario: Deep link
- **WHEN** a browser requests `/receipts/5c1d` in production
- **THEN** the server returns `index.html` with 200 and `Cache-Control: no-cache`

#### Scenario: Hashed bundle
- **WHEN** a browser requests `/assets/index-3f9a1c2b.js`
- **THEN** the response is cached as immutable for one year

#### Scenario: Missing asset
- **WHEN** a browser requests `/assets/stale` with no extension
- **THEN** the server returns `index.html` marked `no-cache`, never immutable

### Requirement: Development-only API tooling
In Development only, the host SHALL publish its OpenAPI document and a Scalar reference page, and SHALL check every 2xx JSON response under `/api/` against the generated OpenAPI schema. A mismatch SHALL be logged as a warning and SHALL NOT change the response. Outside Development, none of these SHALL be exposed, and HSTS SHALL be sent.

#### Scenario: Schema drift in Development
- **WHEN** an endpoint returns a body missing a required field in Development
- **THEN** the caller still gets the response and the server logs a validation warning

### Requirement: Client error normalisation
The React client SHALL turn every failed response, other than 204, 205 and 304, into an error object with a numeric `status` equal to the real HTTP status. A problem document whose `status` already matches SHALL pass through unchanged. A bodiless failure SHALL become `{ status }`. A non-JSON or bare-string body SHALL become `{ status, detail }` with the trimmed text. A JSON array body SHALL be left as it is.

#### Scenario: Bare string body
- **WHEN** a 400 response body is the JSON string "Bad date"
- **THEN** the client error is `{ status: 400, detail: "Bad date" }`

#### Scenario: Bodiless 403
- **WHEN** a mutation gets a 403 with no body
- **THEN** the client sees an error with `status` 403, the mutation fails, and no success message appears

#### Scenario: Wrong status in body
- **WHEN** a 400 response body has `"status": "error"`
- **THEN** the client error has `status` 400 and keeps the body's other fields

### Requirement: Client error messages
The client SHALL pick a failure message in this order: the problem's `detail`, then its first field error, then its `title` unless the title is the generic validation title. By default a failed query or mutation SHALL show one error toast, unless its feature shows its own error.

#### Scenario: Conflict detail shown
- **WHEN** creating a card fails with 409 and `detail` "A card named Visa already exists"
- **THEN** the user sees a toast reading "A card named Visa already exists"

#### Scenario: Session expired
- **WHEN** a query fails with 401 after token refresh
- **THEN** the toast reads "Session expired. Please log in again.", and the session ends as described in `authentication`

#### Scenario: Forbidden
- **WHEN** a mutation fails with 403
- **THEN** the toast reads "You do not have permission to perform this action."

#### Scenario: Not found without a reason
- **WHEN** a mutation fails with a bodiless 404
- **THEN** the toast reads "The requested resource was not found."

#### Scenario: Network down
- **WHEN** a request cannot reach the server
- **THEN** the toast reads "Network error. Please check your connection and try again."

### Requirement: Client timeouts and retries
Every client request SHALL time out after 30 seconds unless its caller sets another limit. A timeout SHALL show "Request timed out. Please try again." A failed query SHALL be retried once, but not after a 5xx response or a cancellation. Mutations SHALL NOT be retried automatically.

#### Scenario: No retry on 5xx
- **WHEN** a query fails with 503
- **THEN** the client does not retry it automatically

#### Scenario: Slow request
- **WHEN** a request gets no response within 30 seconds
- **THEN** it is aborted and the toast reads "Request timed out. Please try again."
