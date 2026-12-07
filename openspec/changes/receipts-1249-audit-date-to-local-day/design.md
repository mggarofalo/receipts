# Design

## Decisions

- **Fix the client, keep the API (client).** The server's rule ("before the next calendar day of the value, read in the value's own offset") already gives the right answer when the value carries the local offset. Sending one keeps the API contract and its other callers unchanged. *Alternative:* the client sends the next local midnight and the server uses the instant as given. Rejected: it changes what `dateTo` means for every API caller.
- **Offset of the day's end.** `toLocalDateBound` formats the chosen date with the offset of the following local midnight. On a daylight-saving day the start and end offsets differ, and the server adds one day in the value's offset, so the end offset makes the bound exactly the next local midnight.
