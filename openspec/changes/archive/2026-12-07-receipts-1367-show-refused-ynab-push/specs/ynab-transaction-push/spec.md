## MODIFIED Requirements

### Requirement: Push feedback in the client
After a push answered with 200, the client SHALL toast `error` as a warning when it is present. With no `error`, it SHALL toast "YNAB push status needs review before retrying" for `pending` or `unknown`, else "Pushed {n} transaction(s) to YNAB". A push answered with an error status other than a refused push (see "Refused push in the client") SHALL show one inline alert and no toast. The push response SHALL stand only until a newer stored status is read.

#### Scenario: Synced with splits
- **WHEN** a push returns 200 with two pushed transactions, one with 3 subtransactions
- **THEN** the card shows "2 transaction(s) pushed with category splits"

#### Scenario: Refused push in the browser
- **WHEN** the user clicks "Push to YNAB" and the server answers 400 with a push result whose `error` is "Unmapped envelopes found."
- **THEN** the card shows "Unmapped envelopes found." instead of a generic failure, and the client toasts it

#### Scenario: Other error answer
- **WHEN** the server answers a push with a 400 problem document
- **THEN** the card shows one alert with its `detail` and no toast

## ADDED Requirements

### Requirement: Refused push in the client
When the server answers a single push with 400 and a push-result body, the client SHALL treat that body as the push's outcome. It SHALL toast `error` as a warning for `pending` or `unknown`, and as an error otherwise. The card SHALL show the `error`, the unmapped envelopes and the items without an envelope.

#### Scenario: Unmapped envelope named
- **WHEN** the server answers a push with 400 and a push result listing unmapped envelope "Food"
- **THEN** the card shows "Unmapped envelopes: Food" with a link to YNAB Settings

#### Scenario: Uncertain push refused
- **WHEN** the server answers a push with 400 and a push result whose `operationStatus` is `unknown`
- **THEN** the client toasts its `error` as a warning and the card shows it
