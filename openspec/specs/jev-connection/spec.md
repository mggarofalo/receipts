# jev-connection Specification

## Purpose

Defines how an Admin sees whether the Jev (TypeSafe) API key is configured and can check that it authenticates. It covers the server configuration, the passive status read, the explicit connection check, and the Jev connection card in Settings. A passing check is not consent and does not enable assistance; consent, requests and classification writes belong to `category-assistance`.

## Requirements

### Requirement: Server configuration
The API key SHALL come only from the server setting `TYPESAFE_API_KEY`. `Jev:Enabled` SHALL default to true, and `Jev__Enabled=false` SHALL disable the connection. Each status read and check SHALL use the current settings. Nothing about a checked key or its model list SHALL be stored on the server.

#### Scenario: Disabled by setting
- **WHEN** the API runs with `Jev__Enabled=false` and a key is set
- **THEN** status and check both report `disabled`

### Requirement: Admin only
`GET /api/jev/status` and `POST /api/jev/check` SHALL require the Admin role. An anonymous caller SHALL receive 401 and a non-Admin a bodiless 403. Both SHALL answer 200 with `state`, `reason` and `models`.

#### Scenario: Ordinary user
- **WHEN** a user with the User role posts to `/api/jev/check`
- **THEN** the server returns 403 and sends no request to Jev

### Requirement: Passive status
`GET /api/jev/status` SHALL never contact Jev. It SHALL return `disabled` with reason `disabled` when the connection is disabled, `missing` with reason `missingKey` when no key is set, and otherwise `configuredUnverified` with reason `notChecked`. `models` SHALL be empty. A status read after a successful check SHALL again return `configuredUnverified`.

#### Scenario: Key configured
- **WHEN** an Admin reads status with a key set and Jev enabled
- **THEN** the server returns `configuredUnverified` with reason `notChecked`, and no request is sent

### Requirement: Explicit check
`POST /api/jev/check` SHALL return the passive status without contacting Jev when the connection is disabled or the key is missing. Otherwise it SHALL send one `GET https://api.typesafe.ai/v1/models` with the key as a bearer token. The check SHALL time out after 10 seconds, retry nothing, and follow no redirects. It SHALL send no receipt data and make no inference request.

#### Scenario: Missing key
- **WHEN** an Admin checks with no `TYPESAFE_API_KEY` set
- **THEN** the server returns `missing` with reason `missingKey` and makes no request

#### Scenario: One attempt only
- **WHEN** Jev answers the check with 503
- **THEN** the server sends no second request and returns `unavailable`

### Requirement: Check outcomes
A valid model list SHALL return `connected` with reason `authenticationVerified` and the distinct model names. A 401 or 403 SHALL return `invalid` with `authenticationRejected`. Every other failure SHALL return `unavailable`: 429 as `rateLimited`, a timeout as `timeout`, and any other error status, network failure, non-JSON body or body over 64 KiB as `providerUnavailable`. Other outcomes SHALL carry no models.

#### Scenario: Valid key
- **WHEN** Jev returns 200 with `{"models":[{"name":"jev-latest"}]}`
- **THEN** the server returns `connected`, reason `authenticationVerified`, and models `["jev-latest"]`

#### Scenario: Rejected key
- **WHEN** Jev returns 401
- **THEN** the server returns `invalid` with reason `authenticationRejected`

### Requirement: Malformed model lists
A JSON body without a `models` list, or with a model whose name is blank, longer than 200 characters or contains the key, SHALL return `unavailable` with reason `invalidResponse`. An empty `models` list SHALL return `connected` with no models.

#### Scenario: Malformed list
- **WHEN** Jev returns 200 with `{"models":[{}]}`
- **THEN** the server returns `unavailable` with reason `invalidResponse`

#### Scenario: Missing list
- **WHEN** Jev returns 200 with `{}`
- **THEN** the server returns `unavailable` with reason `invalidResponse`

### Requirement: Provider text is never exposed
The response SHALL carry only the fixed state, a fixed application reason and model names. It SHALL never include Jev's error body, an exception message or the key.

#### Scenario: Error body
- **WHEN** Jev returns 500 with an error body
- **THEN** the response is `unavailable` with reason `providerUnavailable`, and the error body is not returned

### Requirement: A key change during a check discards the result
If the key or the enabled setting changes while a check is in flight, the check SHALL return the passive status for the new settings instead of its result. If the caller cancels the request, the check SHALL stop without returning a result.

#### Scenario: Rotated key
- **WHEN** the key changes while a check is waiting for Jev
- **THEN** the check returns `configuredUnverified` for the new key, not `connected`

### Requirement: Jev connection card
The Settings page SHALL show a **Jev connection** card to Admins only. It SHALL read the passive status on load and never check by itself. It SHALL always show the line "Classification assistance is not enabled.", whatever the assistance consent state. It SHALL label states "Not configured", "Disabled", "Not checked", "Connected", "Invalid credentials" and "Unavailable". A **Setup** section SHALL say to set `TYPESAFE_API_KEY` on the API server, restart it and check.

#### Scenario: Assistance turned on
- **WHEN** an Admin has given assistance consent and opens Settings
- **THEN** the card still shows "Classification assistance is not enabled."

#### Scenario: Status failed to load
- **WHEN** the status read fails
- **THEN** the card shows "Connection status unavailable." and no button

### Requirement: Checking from the card
**Check connection** SHALL appear only when the state is neither `missing` nor `disabled`. A successful check SHALL replace the shown status, and `connected` SHALL list the models. A failed check request SHALL show "Connection check unavailable. Try again." and hide the models.

#### Scenario: Explicit check from the card
- **WHEN** an Admin sees "Not checked" and selects Check connection, and Jev accepts the key
- **THEN** the card shows "Connected" and lists the models

#### Scenario: Not configured
- **WHEN** the status is `missing`
- **THEN** the card shows "Not configured" and no Check connection button
