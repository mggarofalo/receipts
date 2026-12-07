## ADDED Requirements

### Requirement: Audit page date range follows the local day
The Audit page SHALL send the To date as the chosen calendar date at midnight with the browser's UTC offset at the end of that day, so the range includes the whole chosen day in the browser's time zone. It SHALL send the From date as the instant the chosen day starts in that time zone.

#### Scenario: West of UTC
- **WHEN** an Admin in America/New_York picks To = 2026-12-05
- **THEN** the client sends `dateTo=2026-12-05T00:00:00-05:00`, and a change at 8 pm local that day (01:00Z on 12-06) is listed

#### Scenario: East of UTC
- **WHEN** an Admin in Australia/Sydney picks To = 2026-12-05
- **THEN** the client sends `dateTo=2026-12-05T00:00:00+11:00`, and a change at 11 pm local that day is listed
