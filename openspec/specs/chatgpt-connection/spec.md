# chatgpt-connection Specification

## Purpose

Defines the optional ChatGPT connection that normalization suggestions run on. It covers the designated Admin owner, explicit consent, the device sign-in flow, saved credentials and their binding, connection status, disconnect, the side effects of any connection change, the connection part of the ChatGPT tab, and the operator login, logout, status and probe commands. Requesting, dispatching and managing suggestion runs, and what data a run sends, belong to `normalization-ai`.

## Requirements

### Requirement: One configured owner
Every `/api/normalization-ai` route, including the run routes in `normalization-ai`, SHALL require the Admin role: an anonymous caller SHALL receive 401 and a non-Admin a bodiless 403. The integration SHALL be usable only when `ChatGpt:Enabled` is true and `ChatGpt:OwnerUserId` names a user, and only by that user. On the sign-in, cancel and disconnect routes, an unconfigured deployment SHALL return 503 `not_configured` and another Admin 403 `owner_required`.

#### Scenario: Ordinary user
- **WHEN** a user with the User role calls `GET /api/normalization-ai/connection`
- **THEN** the server returns 403 without a body

#### Scenario: Another Admin
- **WHEN** an Admin who is not the configured owner posts to `/api/normalization-ai/connection/sign-in`
- **THEN** the server returns 403 with code `owner_required` and the `detail` "Only the designated ChatGPT connection owner can manage sign-in."

#### Scenario: Integration switched off
- **WHEN** `ChatGpt:Enabled` is false and the owner posts to `/api/normalization-ai/connection/disconnect`
- **THEN** the server returns 503 with code `not_configured`

### Requirement: Connection status
`GET /api/normalization-ai/connection` SHALL return 200 to any Admin with `configured`, `isOwner`, `credentialsPresent`, `generation`, `models` and `busy`. A non-owner SHALL get `isOwner` false and no credentials or models. For the owner, `credentialsPresent` SHALL be true only when credentials are bound to the current owner and generation, and `models` SHALL then list the cached model IDs. A runner that cannot answer SHALL return 503 with code `provider_unavailable`.

#### Scenario: Not configured
- **WHEN** an Admin reads the connection while `ChatGpt:OwnerUserId` is empty
- **THEN** the server returns 200 with `configured` false

#### Scenario: No inference
- **WHEN** the owner reads the connection with valid credentials
- **THEN** the response lists cached models and no inference request is sent

### Requirement: Busy connection
The connection status SHALL report `busy` true, with `credentialsPresent` false and no models, while a connection change is in progress, while any run is queued or running, or while the runner is busy.

#### Scenario: Run in flight
- **WHEN** the owner reads the connection while one run is queued
- **THEN** the response has `busy` true and an empty model list

### Requirement: Sign-in needs explicit owner consent
`POST /api/normalization-ai/connection/sign-in` and `POST /api/normalization-ai/connection/reconnect` SHALL behave the same, and each SHALL require `ownerConsent` true. Missing or false consent SHALL return 400 with the `detail` "Confirm that you own and authorize use of the ChatGPT plan for this deployment." and start nothing. Signing in SHALL NOT turn on post-save suggestions or send an inference request.

#### Scenario: Consent not given
- **WHEN** the owner posts to sign-in with `ownerConsent` false
- **THEN** the server returns 400 and no device code is requested

### Requirement: Device sign-in attempt
A sign-in SHALL return an attempt `id` and a `state`: `starting`, `waiting`, `success`, `cancelled`, `expired`, `rejected`, `busy`, `reconnect` or `restart`. Only a `waiting` attempt SHALL carry `verificationUrl`, `userCode` and `localExpiresAt`. `GET /api/normalization-ai/connection/sign-in/{id}` SHALL return the attempt's current state.

#### Scenario: Code shown while waiting
- **WHEN** the runner reports a device code that expires in 900 seconds
- **THEN** polling the attempt returns `waiting` with the verification URL, the user code and a local expiry 900 seconds ahead

#### Scenario: Terminal state hides the code
- **WHEN** the attempt reaches `success`
- **THEN** the response carries no verification URL, user code or expiry

### Requirement: Sign-in outcomes
An expired device code SHALL end the attempt as `expired`, a rejected one as `rejected`, and any other provider failure as `reconnect`. The attempt SHALL end as `success` only after the owner's consent is saved against the new connection generation. Attempts SHALL live only in server memory, so an unknown `id`, including one from before an API restart, SHALL return `restart`.

#### Scenario: Consent cannot be saved
- **WHEN** the device code is approved but the connection changed before consent was saved
- **THEN** the attempt ends as `reconnect`, not `success`

#### Scenario: Restarted server
- **WHEN** the owner polls an attempt ID after the API restarted
- **THEN** the server returns state `restart`

### Requirement: One connection operation at a time
Only one sign-in, disconnect, command-line login or command-line logout SHALL run at a time per credential volume. Starting a sign-in while this server's attempt is unfinished SHALL return that attempt's `id` with state `busy`. Starting one while another process holds the connection SHALL return `busy` with an all-zero `id`.

#### Scenario: Second start
- **WHEN** the owner starts a sign-in while an earlier attempt is still `waiting`
- **THEN** the response has the earlier attempt's `id` and state `busy`

### Requirement: Cancel sign-in
`POST /api/normalization-ai/connection/sign-in/{id}/cancel` SHALL stop the attempt, wait for it to end, and return its final state. It SHALL NOT log out, so credentials saved before the cancel can remain on disk. Cancelling an unknown `id` SHALL return `restart`.

#### Scenario: Cancel while waiting
- **WHEN** the owner cancels a `waiting` attempt
- **THEN** the server returns state `cancelled` and does not remove credentials

### Requirement: Disconnect
`POST /api/normalization-ai/connection/disconnect` SHALL remove this server's saved credentials and return 204. While another connection operation is in progress, including an unfinished sign-in, it SHALL return 409 with the `detail` "Another connection operation is in progress.". Disconnect SHALL NOT revoke access on the ChatGPT account itself.

#### Scenario: Disconnect during sign-in
- **WHEN** the owner disconnects while a sign-in attempt is `waiting`
- **THEN** the server returns 409 and the attempt continues

#### Scenario: Disconnect
- **WHEN** the owner disconnects with no other operation running
- **THEN** the server returns 204 and a later status shows `credentialsPresent` false

### Requirement: A connection change fences outstanding work
Each successful sign-in or reconnect, and each disconnect, command-line login or logout, SHALL start a new connection generation, even if the command-line one fails or is cancelled; so SHALL an owner change or database restore. A sign-in that fails, expires or is cancelled SHALL start one only if the saved credentials changed. The fence SHALL cancel every queued, running, ready and unknown suggestion run (see `normalization-ai`) with code `context_changed`.

#### Scenario: Reconnect with ready suggestions
- **WHEN** the owner reconnects successfully while a run is `ready` with pending suggestions
- **THEN** that run becomes `cancelled` with code `context_changed`, and its sources can be requested again

#### Scenario: Cancelled sign-in
- **WHEN** the owner, already connected, starts a reconnect and cancels it before approving the code
- **THEN** status still shows `credentialsPresent` true, the connection generation is unchanged, and a `ready` run keeps its pending suggestions

### Requirement: A connection change also stops related work
The same fence SHALL turn off post-save suggestions (see `normalization-review-inbox`) and cancel their outstanding admissions. It SHALL also move every unsettled catalog operation, previews included, to `restored` with error code `context_changed` (see `normalization-catalog-operations`). The owner SHALL turn post-save suggestions on again explicitly.

#### Scenario: Post-save suggestions on
- **WHEN** the owner disconnects while post-save suggestions are enabled
- **THEN** post-save suggestions are off and stay off after the next sign-in until the owner enables them

#### Scenario: Open catalog preview
- **WHEN** the owner reconnects while a catalog history preview is open
- **THEN** the preview's operation becomes `restored` with error code `context_changed`, and a new preview is needed

### Requirement: Redacted connection errors
The connection routes SHALL send `Cache-Control: no-store`, `Pragma: no-cache` and `Referrer-Policy: no-referrer`. Their problem documents SHALL use fixed text and SHALL never echo provider codes, messages or extensions. A busy connection SHALL return 409 with "Another connection operation is in progress.". Any other failure SHALL return 503 with code `unavailable`.

#### Scenario: Provider error text
- **WHEN** disconnect fails with a provider error that contains private text
- **THEN** the server returns 503 with code `unavailable` and the `detail` "ChatGPT is unavailable. Check the server connection and try again.", without the private text

### Requirement: ChatGPT tab
The Normalized Descriptions page SHALL show a **ChatGPT** tab to Admins only. When the integration is not configured it SHALL say so and show the viewer's user ID. To a non-owner it SHALL say the connection belongs to the designated administrator. To the owner it SHALL show the status, sign-in controls, **Refresh connection status** and its recent runs (see `normalization-ai`). While busy, the status SHALL refresh by itself until the connection is free.

#### Scenario: Not configured
- **WHEN** an Admin opens the ChatGPT tab on a deployment without an owner
- **THEN** the tab says ChatGPT normalization is not configured and shows the Admin's user ID

#### Scenario: Another Admin
- **WHEN** an Admin who is not the owner opens the ChatGPT tab
- **THEN** the tab says the connection belongs to the designated administrator and shows no sign-in controls

### Requirement: Sign-in controls in the client
The owner SHALL tick "I own this ChatGPT account and authorize Receipts to use my plan." before **Sign in with ChatGPT**, or **Reconnect ChatGPT** when credentials exist; the tick clears after each submit. The client SHALL keep polling a starting or waiting attempt until it ends. **Cancel sign-in** SHALL warn that credentials may already be saved, and **Disconnect ChatGPT** SHALL ask for confirmation.

#### Scenario: Busy reply
- **WHEN** the server answers a sign-in with 409
- **THEN** the client shows "ChatGPT is busy. Finish or cancel the active operation, then try again."

#### Scenario: Disconnect confirmation
- **WHEN** the owner selects Disconnect ChatGPT and then Keep connection
- **THEN** no request is sent

### Requirement: Device code display
The client SHALL show the user code and an **Open OpenAI sign-in** link only while the attempt is `waiting`, the URL is exactly `https://auth.openai.com/codex/device`, and the deadline is in the future. It SHALL hide both when the deadline passes. The link SHALL open in a new tab without a referrer.

#### Scenario: Unexpected URL
- **WHEN** a waiting attempt reports a verification URL on another host
- **THEN** the client shows the waiting message but no code and no link

### Requirement: Operator command line
The API SHALL accept `--chatgpt-login --owner OWNER --consent`, `--chatgpt-logout`, `--chatgpt-status` and `--chatgpt-probe MODEL`. These SHALL run without starting the web server or background workers. Login SHALL require OWNER to equal the configured owner, print the device URL and code, and fence outstanding work like any connection change. Logout SHALL remove the local credentials. Status SHALL print credential presence and cached model IDs.

#### Scenario: Wrong owner
- **WHEN** an operator runs `--chatgpt-login --owner someone-else --consent`
- **THEN** the command prints "Normalization operation failed (owner_required)." and exits 1 without starting a login

#### Scenario: Status while busy
- **WHEN** an operator runs `--chatgpt-status` while a run holds the runner
- **THEN** the command says ChatGPT is busy and exits 1

### Requirement: Synthetic probe
`--chatgpt-probe MODEL` SHALL require a configured owner, bound credentials and a model in the cached list. It SHALL send one synthetic item, "HOT DOG BUNS 8CT", and succeed only if the reply passes validation. It SHALL exit 2 for a model not in the list. No receipt data SHALL be sent or changed.

#### Scenario: Unknown model
- **WHEN** an operator probes a model the connection does not list
- **THEN** the command exits 2 without sending a request

#### Scenario: Probe succeeds
- **WHEN** the model returns a valid reply for the synthetic item
- **THEN** the command reports that synthetic inference passed validation and exits 0

### Requirement: Command-line errors stay redacted
Every `--chatgpt-*` command, including the evaluation commands in `normalization-ai`, SHALL exit 2 for bad arguments after printing the usage, 130 when interrupted, and 1 for other errors. Errors SHALL print only a fixed category, never credentials, exception messages or provider text.

#### Scenario: Bad arguments
- **WHEN** an operator runs `--chatgpt-login` without `--consent`
- **THEN** the command prints the usage and exits 2

#### Scenario: Unexpected failure
- **WHEN** a command fails with an exception that contains a token
- **THEN** the command prints a fixed failure message without the token and exits 1

### Requirement: A sign-in pauses the connection until it ends
While a sign-in or reconnect is in progress the connection SHALL be paused: status reports `busy` and no queued run starts, but nothing is cancelled, a run already in flight finishes, and the existing credentials stay bound. When the attempt ends without success and the saved credentials are unchanged, the pause SHALL lift with no fence. If the credentials changed or cannot be read, the attempt SHALL fence and unbind as a disconnect does.

#### Scenario: Failed reconnect keeps the old connection
- **WHEN** a reconnect expires or is rejected and the saved credentials did not change
- **THEN** the previous connection, post-save suggestions setting and open catalog operations are unchanged, and queued runs start again

#### Scenario: Run in flight during a sign-in
- **WHEN** a sign-in starts while a run's inference is in progress
- **THEN** the run finishes and its result is kept; only a successful sign-in later fences it

#### Scenario: Credentials changed by a failed attempt
- **WHEN** a sign-in fails after the saved credentials changed
- **THEN** the connection is fenced and unbound, and status shows `credentialsPresent` false until a later sign-in succeeds
