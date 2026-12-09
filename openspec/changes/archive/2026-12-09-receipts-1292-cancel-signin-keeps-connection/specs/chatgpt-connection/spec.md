## MODIFIED Requirements

### Requirement: A connection change fences outstanding work
Each successful sign-in or reconnect, and each disconnect, command-line login or logout, SHALL start a new connection generation, even if the command-line one fails or is cancelled; so SHALL an owner change or database restore. A sign-in that fails, expires or is cancelled SHALL start one only if the saved credentials changed. The fence SHALL cancel every queued, running, ready and unknown suggestion run (see `normalization-ai`) with code `context_changed`.

#### Scenario: Reconnect with ready suggestions
- **WHEN** the owner reconnects successfully while a run is `ready` with pending suggestions
- **THEN** that run becomes `cancelled` with code `context_changed`, and its sources can be requested again

#### Scenario: Cancelled sign-in
- **WHEN** the owner, already connected, starts a reconnect and cancels it before approving the code
- **THEN** status still shows `credentialsPresent` true, the connection generation is unchanged, and a `ready` run keeps its pending suggestions

## ADDED Requirements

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
