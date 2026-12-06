# realtime-updates Specification

## Purpose

Realtime updates tell every signed-in browser session that data changed, so open pages refresh without a reload. The server keeps one SignalR hub at `/hubs/entities` and broadcasts coalesced change notifications only after a write commits. The client refreshes the affected queries, shows a short toast for changes made elsewhere, and recovers after a dropped connection. Sign-in, token issue and account lifecycle rules belong to `authentication`; the connection indicator's place in the page chrome belongs to `app-shell`.

## Requirements

### Requirement: Only signed-in browser sessions may connect
The entity hub SHALL be served at `/hubs/entities` and SHALL accept only a JWT access token that carries a `security_stamp` claim. An API key SHALL be refused: the negotiate request returns 401. Because a WebSocket upgrade cannot carry an `Authorization` header, the server SHALL also read the JWT from the `access_token` query parameter, but only on paths under `/hubs`.

#### Scenario: API key is refused
- **WHEN** a caller sends `POST /hubs/entities/negotiate?negotiateVersion=1` with a valid API key and no JWT
- **THEN** the server returns 401
- **AND** the same API key still gets 200 from an ordinary API endpoint

#### Scenario: JWT with the current stamp
- **WHEN** a signed-in user negotiates with a JWT whose `security_stamp` matches their account
- **THEN** the negotiate request succeeds and the connection opens

#### Scenario: Token in the query string elsewhere
- **WHEN** a request to `/api/receipts` carries a valid JWT only in `?access_token=`
- **THEN** the token is ignored and the request is treated as unauthenticated

### Requirement: Revoked sessions lose their connection
The server SHALL close a user's open hub connections as soon as it revokes their credentials: when an Admin resets the user's password, when the user changes their own password, when the user's roles change, and when the user is disabled or re-enabled (see `user-administration`). A connection SHALL also close when its access token expires.

#### Scenario: Admin resets a password
- **WHEN** an Admin resets user U's password while U has two browser tabs connected
- **THEN** both of U's hub connections are closed at once

#### Scenario: Own password change
- **WHEN** user U changes their password from one tab
- **THEN** U's open hub connections are closed after the new session is saved, and that tab reconnects with its new token

#### Scenario: Disabled user
- **WHEN** an Admin disables user U while U is connected
- **THEN** U's hub connections are closed at once

### Requirement: Audience is rechecked before every broadcast
Before each broadcast the server SHALL recheck every open connection against its user's live account. A connection SHALL receive the broadcast only if its user still exists, is not locked out or disabled, and still has the security stamp the connection authenticated with. A connection that fails the check SHALL be closed and SHALL receive nothing.

#### Scenario: Disabled user
- **WHEN** user U is disabled while connected and another user then saves a receipt
- **THEN** U's connection is closed and U receives no notification for that save

#### Scenario: Valid users still receive
- **WHEN** users A and B are connected with current stamps and a receipt is saved
- **THEN** both A and B receive the notification

### Requirement: Every authorized session receives every notification
A notification SHALL go to every authorized hub connection, whatever the user's role. Notifications SHALL NOT be filtered by who owns or made the change. The author's own connections SHALL receive their own changes too.

#### Scenario: User sees an Admin's change
- **WHEN** an Admin deletes a card while a User-role session is connected
- **THEN** the User-role session receives a `card` `deleted` notification

### Requirement: Notification shape
The server SHALL call the client method `EntityChanged` with one object holding `entityType`, `changeType`, `id`, `count`, `userId`, `authMethod`, `connectionId` and `suppressToast`. `id` SHALL always be null on the wire, even for a single-entity change. `count` SHALL be the number of changes coalesced into the notification.

#### Scenario: Single update
- **WHEN** a user updates one account
- **THEN** connected sessions receive `entityType` "account", `changeType` "updated", `id` null and `count` 1

### Requirement: Wire names
`entityType` SHALL be one of `receipt`, `receipt-item`, `transaction`, `adjustment`, `account`, `card`, `category`, `subcategory`, `item-template`, `item-embedding`, `normalized-description`, `duplicate-acceptance`, `backup-import`, `taxonomy`, `ynab-budget`, `ynab-mapping`, `ynab-sync-record` or `ynab-sync-event`. `changeType` SHALL be one of `created`, `updated` or `deleted`. These strings SHALL NOT change, because clients key their refresh on them.

#### Scenario: Receipt item created
- **WHEN** a receipt item is created
- **THEN** the notification has `entityType` "receipt-item" and `changeType` "created"

### Requirement: Notify only after a committed change
The server SHALL publish a notification only after the write it describes has committed. A refused request, such as one answered 400, 404 or 409, SHALL publish nothing, and so SHALL a bulk call that names no ids. A successful update of an existing record SHALL publish even when no field changed.

#### Scenario: Update of a missing account
- **WHEN** a user sends `PUT /api/accounts/{id}` for an id that does not exist
- **THEN** the server returns 404 and no `account` notification is sent

#### Scenario: Delete refused by a reference
- **WHEN** an Admin deletes an account that a card still references
- **THEN** the server returns 409 with a `detail` and no `account` notification is sent

#### Scenario: Successful delete
- **WHEN** an Admin deletes an unreferenced account
- **THEN** the server returns 204 and sends an `account` `deleted` notification

#### Scenario: Update with no changes
- **WHEN** a user sends `PUT /api/accounts/{id}` for an existing account with its current values
- **THEN** the server returns 204 and sends an `account` `updated` notification

### Requirement: Changes are coalesced each second
The server SHALL collect changes and flush them every 1 second, so a change is normally sent within 2 seconds of its commit. Changes with the same entity type, change type, origin user, auth method, origin connection and `suppressToast` flag SHALL become one notification whose `count` is their total. Changes that differ in any of these SHALL be sent as separate notifications. A bulk change with no ids SHALL send nothing.

#### Scenario: Bulk create
- **WHEN** a user creates 3 transactions in one batch request
- **THEN** the next flush sends one `transaction` `created` notification with `count` 3

#### Scenario: Different origins stay apart
- **WHEN** users A and B each update a receipt within the same second
- **THEN** the flush sends two `receipt` `updated` notifications, one attributed to each user

#### Scenario: Empty bulk change
- **WHEN** a bulk delete names no ids
- **THEN** no notification is sent

### Requirement: Origin attribution
Each notification SHALL name its origin. `userId` SHALL be the id of the user whose request made the change. `authMethod` SHALL be `jwt` for a JWT caller, `apikey` for an API-key caller, and null when the request was not authenticated. `connectionId` SHALL be the value of the request's `X-SignalR-Connection-Id` header only when that header names an open hub connection of the same user; otherwise it SHALL be null. Work done outside an HTTP request SHALL have all three fields null.

#### Scenario: Header names another user's connection
- **WHEN** user A sends a write with `X-SignalR-Connection-Id` set to user B's open connection
- **THEN** the notification has `userId` A and `connectionId` null

#### Scenario: Made-up connection ids
- **WHEN** a user sends many writes, each with a different unknown `X-SignalR-Connection-Id`
- **THEN** they coalesce into one notification with `connectionId` null

#### Scenario: API key write
- **WHEN** a user creates a receipt with an API key
- **THEN** the notification has that user's `userId` and `authMethod` "apikey"

### Requirement: Background work is silent
Changes committed by background work SHALL be published with `suppressToast` true. This SHALL cover at least the normalization resolver, the approved-mapping worker, the category-assistance auto-writer, restructure plan application, embedding generation, catalog curation writes, and YNAB sync-record cascades from receipt and transaction changes. Silent and non-silent changes SHALL never share a notification.

#### Scenario: Embedding worker
- **WHEN** the embedding worker stores a batch of item embeddings
- **THEN** sessions receive an `item-embedding` `updated` notification with `suppressToast` true

#### Scenario: Silent and visible in one second
- **WHEN** a silent and a visible `receipt-item` `updated` change happen in the same second
- **THEN** two notifications are sent, one with `suppressToast` true and one with false

### Requirement: Broad notifications for bulk operations
Purging the trash SHALL publish a `deleted` notification for each of `receipt`, `receipt-item`, `transaction`, `adjustment`, `account`, `category`, `subcategory` and `item-template`. A backup import publishes a `backup-import` notification as described in `portable-backup`.

#### Scenario: Empty trash
- **WHEN** an Admin purges the trash
- **THEN** connected sessions receive eight `deleted` notifications, one for each of those entity types

### Requirement: Delivery is best effort
Notifications SHALL be live hints, not a durable log. When no authorized connection is open at flush time, pending notifications SHALL be dropped. When sending fails, or the audience check itself fails, the unsent notifications SHALL be kept and retried on the next flush without double counting. On shutdown the server SHALL make one last flush.

#### Scenario: Nobody connected
- **WHEN** a receipt is saved while no session is connected, and a session connects later
- **THEN** that session never receives the old notification

#### Scenario: Send fails
- **WHEN** the hub fails to send a `card` `updated` notification with `count` 2, and one more card update arrives before the next flush
- **THEN** the next flush sends one `card` `updated` notification with `count` 3

### Requirement: Client connects while signed in
The client SHALL open one hub connection while a user is signed in and SHALL close it when the session ends. While connected, every HTTP API request SHALL carry the current connection id in the `X-SignalR-Connection-Id` header. The client SHALL show the connection state as "Live", "Reconnecting" or "Offline".

#### Scenario: Sign out
- **WHEN** the user signs out
- **THEN** the hub connection stops, the stored connection id is cleared, and pending change toasts are dropped

#### Scenario: Dropped connection
- **WHEN** the connection drops and SignalR begins reconnecting
- **THEN** the indicator shows "Reconnecting" and API requests stop sending the old connection id

### Requirement: Pages refresh on notifications
On each notification the client SHALL refresh the data that the changed entity type can affect. Data shown on screen SHALL refetch, and other cached data SHALL refetch the next time it is shown. An unknown entity type SHALL refresh nothing. A notification from the user's own connection SHALL still refresh.

#### Scenario: Remote receipt edit
- **WHEN** another user updates a receipt while this user has the dashboard open
- **THEN** the dashboard queries refetch

#### Scenario: Ledger change
- **WHEN** a `receipt`, `receipt-item`, `transaction` or `adjustment` notification arrives
- **THEN** receipts, items, transactions, adjustments, trips, reports, dashboard and receipt-derived YNAB views refresh

#### Scenario: Own change
- **WHEN** a notification names this tab's own connection id
- **THEN** the affected queries still refresh

#### Scenario: Template created
- **WHEN** an `item-template` `created` notification arrives
- **THEN** template queries refresh but similar-item results stay until the embedding notification arrives

#### Scenario: Unknown type
- **WHEN** a notification arrives with `entityType` "widget"
- **THEN** no query is refreshed

### Requirement: Change toasts
The client SHALL show an info toast for a change made elsewhere and none for a change from its own connection or one marked `suppressToast`. The toast SHALL name the origin: "in another of your sessions" for the same user's other JWT session, "via your API key" for that user's API key, and "by another user" for anything else, including background work with no origin. Toasts SHALL be buffered for 5 seconds and merged by entity, change and origin.

#### Scenario: Own change
- **WHEN** the user saves a receipt and the notification names this tab's connection id
- **THEN** queries refresh and no toast appears

#### Scenario: One remote change
- **WHEN** another user updates one card
- **THEN** a toast reads "A card was updated by another user"

#### Scenario: Own API key
- **WHEN** a script using this user's API key creates a receipt
- **THEN** a toast reads "A receipt was created via your API key"

#### Scenario: Several remote changes
- **WHEN** another user creates 2 transactions, then 1 more within 5 seconds
- **THEN** one toast reads "3 transactions were created by another user"

### Requirement: Reconnect and catch-up
SignalR SHALL reconnect an established connection automatically. If the first start fails, or automatic reconnection gives up, the client SHALL retry with delays of 1, 2, 4, 8 and 16 seconds, then every 30 seconds, until it connects or the session ends. After every connect or reconnect the client SHALL refresh all domain data, because changes may have been missed. This catch-up SHALL show no toast and SHALL skip auth and admin queries.

#### Scenario: Server restart
- **WHEN** the API restarts and SignalR's automatic reconnect attempts are exhausted
- **THEN** the client retries after 1 s, then 2 s, 4 s and so on up to 30 s, and the indicator shows "Offline" between attempts

#### Scenario: Catch-up after reconnect
- **WHEN** the connection is restored after a receipt was edited elsewhere during the outage
- **THEN** the receipt queries refetch without a toast

### Requirement: Hub token handling
The client SHALL give the hub an access token that is not within 30 seconds of expiry, refreshing it first when needed, and SHALL share one pending refresh with HTTP requests. After a dropped connection or a negotiate 401, the client SHALL refresh the token once before retrying, even if it has not expired. If the server refuses that refresh with 401, the client SHALL stop connecting until the credentials change. A network failure during refresh SHALL NOT sign the user out.

#### Scenario: Roles changed
- **WHEN** an Admin changes user U's roles and the server closes U's connection
- **THEN** U's client refreshes its token once and reconnects with the new token

#### Scenario: Refresh refused
- **WHEN** the refresh request returns 401 during a hub reconnect
- **THEN** the client makes no more connection attempts until another part of the app refreshes the credentials
